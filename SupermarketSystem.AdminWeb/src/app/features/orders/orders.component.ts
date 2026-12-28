import { Component, OnInit, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { firstValueFrom, forkJoin } from 'rxjs';
import { ApiClient } from '../../core/api/api-client.service';
import { isRequestCancelled, latestRequest } from '../../core/api/latest-request';
import { newRequestId } from '../../core/api/stable-request-id';
import { ApiController } from '../../core/api/api-controller.enum';
import { OrdersOperation, PaymentMethodsOperation } from '../../core/api/operations';

interface OrderListItemDto {
  id: string;
  customerId: string;
  customerName: string;
  customerPhone: string | null;
  branchId: string;
  status: number;
  deliveryNote: string | null;
  estimatedTotal: number;
  itemCount: number;
  createdAtUtc: string;
  driverId: string | null;
  driverName: string | null;
  /** كوبون خصم الزبون (29/9/2026) - الخصم تقديري لحد التسليم (بينحسب فعليًا على أسعار لحظتها). */
  couponCode?: string | null;
  estimatedCouponDiscount?: number;
  /** مع سائق هلق: المصاري والفكة معه لحد ما يستلمها الكاشير. */
  delivery?: { driverName: string; changeFloat: number; amountDue: number; reportedAtUtc: string | null; reportedPaymentMethodId: string | null } | null;
}

interface DriverDto {
  id: string;
  fullName: string;
}

interface PagedResult<T> {
  items: T[];
  totalCount: number;
}

interface PaymentMethodDto {
  id: string;
  name: string;
}

/**
 * أساس تطبيق الزبائن (نقاش صاحب المشروع) - قائمة الطلبات من جهة
 * الكاشير. "قبول" ما بيخصم مخزون (بس يعلّم التزام بالتجهيز)، "إكمال"
 * (لحظة التسليم الفعلية) هو اللي بينشئ فاتورة بيع حقيقية ويخصم المخزون -
 * راجع تعليق Order.cs بالباك إند للسبب (Cash on Delivery).
 */
@Component({
  selector: 'app-orders',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './orders.component.html',
  styleUrl: './orders.component.css'
})
export class OrdersComponent implements OnInit {
  private readonly loadRequest = latestRequest();
  readonly orders = signal<OrderListItemDto[]>([]);
  readonly paymentMethods = signal<PaymentMethodDto[]>([]);
  readonly drivers = signal<DriverDto[]>([]);
  readonly loading = signal(true);
  readonly errorMessage = signal<string | null>(null);
  readonly actionMessage = signal<string | null>(null);
  readonly processingId = signal<string | null>(null);

  readonly rejectModalOpen = signal(false);
  readonly completeModalOpen = signal(false);
  readonly assignDriverModalOpen = signal(false);
  rejectReason = '';
  completeAmount: number | null = null;
  private expectedAmount: number | null = null;
  completePaymentMethodId = '';
  selectedDriverId = '';
  targetOrder: OrderListItemDto | null = null;

  constructor(private readonly apiClient: ApiClient) {}

  ngOnInit(): void {
    this.loadAll();
  }

  private async loadAll(): Promise<void> {
    this.loading.set(true);
    this.errorMessage.set(null);

    try {
      const [ordersResult, paymentMethodsResult, driversResult] = await this.loadRequest.run(forkJoin([
        this.apiClient.get<PagedResult<OrderListItemDto>>(ApiController.Orders, OrdersOperation.List, undefined, { pageSize: 100 }),
        this.apiClient.get<PaymentMethodDto[]>(ApiController.PaymentMethods, PaymentMethodsOperation.List),
        this.apiClient.get<DriverDto[]>(ApiController.Orders, OrdersOperation.GetDrivers)
      ]));

      this.orders.set(ordersResult.items);
      this.paymentMethods.set(paymentMethodsResult);
      this.drivers.set(driversResult);
      if (paymentMethodsResult.length > 0) this.completePaymentMethodId = paymentMethodsResult[0].id;
    } catch (err) {
      if (isRequestCancelled(err)) return;
      this.errorMessage.set('تعذّر تحميل الطلبات.');
    } finally {
      this.loading.set(false);
    }
  }

  orderStatus(order: OrderListItemDto): string {
    if (!order.delivery) return this.statusLabel(order.status);
    return order.delivery.reportedAtUtc ? 'سلّمه، والمصاري معه' : 'مع السائق';
  }

  statusLabel(status: number): string {
    switch (status) {
      case 1: return 'بانتظار القبول';
      case 2: return 'قيد التجهيز';
      case 3: return 'مكتمل';
      case 4: return 'مرفوض';
      default: return '—';
    }
  }

  async accept(order: OrderListItemDto): Promise<void> {
    this.processingId.set(order.id);
    this.errorMessage.set(null);
    this.actionMessage.set(null);

    try {
      await firstValueFrom(this.apiClient.post(ApiController.Orders, OrdersOperation.Accept, {}, { orderId: order.id }));
      this.actionMessage.set(`تم قبول الطلب - ${order.customerName}.`);
      await this.loadAll();
    } catch {
      this.errorMessage.set('تعذّر قبول الطلب.');
    } finally {
      this.processingId.set(null);
    }
  }

  openRejectModal(order: OrderListItemDto): void {
    this.targetOrder = order;
    this.rejectReason = '';
    this.rejectModalOpen.set(true);
  }

  closeRejectModal(): void {
    this.rejectModalOpen.set(false);
    this.targetOrder = null;
  }

  async confirmReject(): Promise<void> {
    if (!this.targetOrder || !this.rejectReason.trim()) {
      this.errorMessage.set('سبب الرفض إلزامي.');
      return;
    }

    this.processingId.set(this.targetOrder.id);
    this.errorMessage.set(null);

    try {
      await firstValueFrom(
        this.apiClient.post(ApiController.Orders, OrdersOperation.Reject, { reason: this.rejectReason.trim() }, { orderId: this.targetOrder.id })
      );
      this.actionMessage.set('تم رفض الطلب.');
      this.closeRejectModal();
      await this.loadAll();
    } catch {
      this.errorMessage.set('تعذّر رفض الطلب.');
    } finally {
      this.processingId.set(null);
    }
  }

  openCompleteModal(order: OrderListItemDto): void {
    this.targetOrder = order;
    // الكوبون بينطبق بالسيرفر وقت التسليم - المبلغ المتوقع = المجموع ناقص الخصم التقديري.
    this.completeAmount = Math.round((order.estimatedTotal - (order.estimatedCouponDiscount ?? 0)) * 1000) / 1000;
    this.expectedAmount = this.completeAmount;
    const reported = order.delivery?.reportedPaymentMethodId;
    if (reported) this.completePaymentMethodId = reported;
    this.completeModalOpen.set(true);
  }

  closeCompleteModal(): void {
    this.completeModalOpen.set(false);
    this.targetOrder = null;
  }

  async confirmComplete(): Promise<void> {
    // صفر مقبول بس لو الكوبون غطّى الطلب كله.
    const free = this.completeAmount === 0 && this.expectedAmount === 0;
    if (!this.targetOrder || (!free && (!this.completeAmount || this.completeAmount <= 0)) || !this.completePaymentMethodId) {
      this.errorMessage.set('حدّد مبلغًا موجبًا وطريقة الدفع.');
      return;
    }

    this.processingId.set(this.targetOrder.id);
    this.errorMessage.set(null);

    try {
      await firstValueFrom(
        this.apiClient.post(
          ApiController.Orders,
          OrdersOperation.Complete,
          {
            payments: free ? [] : [{ paymentMethodId: this.completePaymentMethodId, amount: this.completeAmount, externalReference: null }],
            clientRequestId: newRequestId()
          },
          { orderId: this.targetOrder.id }
        )
      );
      this.actionMessage.set('تم إكمال الطلب - الفاتورة صدرت والمخزون انخصم.');
      this.closeCompleteModal();
      await this.loadAll();
    } catch (err: unknown) {
      const message =
        err && typeof err === 'object' && 'error' in err
          ? (err as { error?: { detail?: string } }).error?.detail
          : null;
      this.errorMessage.set(message ?? 'تعذّر إكمال الطلب.');
    } finally {
      this.processingId.set(null);
    }
  }

  openAssignDriverModal(order: OrderListItemDto): void {
    this.targetOrder = order;
    this.selectedDriverId = order.driverId ?? (this.drivers().length > 0 ? this.drivers()[0].id : '');
    this.assignDriverModalOpen.set(true);
  }

  closeAssignDriverModal(): void {
    this.assignDriverModalOpen.set(false);
    this.targetOrder = null;
  }

  async confirmAssignDriver(): Promise<void> {
    if (!this.targetOrder || !this.selectedDriverId) {
      this.errorMessage.set('اختر سائقًا.');
      return;
    }

    this.processingId.set(this.targetOrder.id);
    this.errorMessage.set(null);

    try {
      await firstValueFrom(
        this.apiClient.post(
          ApiController.Orders,
          OrdersOperation.AssignDriver,
          { driverId: this.selectedDriverId },
          { orderId: this.targetOrder.id }
        )
      );
      this.actionMessage.set('تم إسناد السائق.');
      this.closeAssignDriverModal();
      await this.loadAll();
    } catch {
      this.errorMessage.set('تعذّر إسناد السائق.');
    } finally {
      this.processingId.set(null);
    }
  }
}
