import { Component, signal, inject } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { ApiClient } from '../../core/api/api-client.service';
import { StableRequestId, newRequestId } from '../../core/api/stable-request-id';
import { roundMoney } from '../../shared/utils/round-money';
import { isRequestCancelled, latestRequest } from '../../core/api/latest-request';
import { ApiController } from '../../core/api/api-controller.enum';
import { SalesOperation, ReturnsOperation, PaymentMethodsOperation } from '../../core/api/operations';

interface SaleInvoiceListItemDto {
  id: string;
  invoiceNumber: string;
  statusCode: number;
  statusTitle: string;
  totalAmount: number;
  totalReturnedAmount: number;
  createdAtUtc: string;
}

interface SaleInvoiceItemDetailDto {
  saleInvoiceItemId: string;
  productId: string;
  productName: string;
  quantity: number;
  quantityReturned: number;
  unitPriceSnapshot: number;
  lineTotal: number;
  /** صافي السطر بعد كل الخصومات - أساس مبلغ الإرجاع. */
  netLineTotal: number;
}

interface SaleInvoiceDetailDto {
  id: string;
  invoiceNumber: string;
  statusCode: number;
  statusTitle: string;
  totalAmount: number;
  totalReturnedAmount: number;
  createdAtUtc: string;
  /** الباقي على الزبون - المرتجع بينزّله أول. */
  remainingDebt?: number;
  items: SaleInvoiceItemDetailDto[];
  /** أقصى مبلغ بيترجّع بكل طريقة دفع. */
  refundableByMethod?: { paymentMethodId: string; paymentMethodName: string; amount: number }[];
}

interface PaymentMethodDto {
  id: string;
  name: string;
  requiresExternalReference: boolean;
}

interface PagedResult<T> {
  items: T[];
  totalCount: number;
}

/** فاتورة إرجاع بالقائمة - نفس RecentReturnItemDto بالباك إند (Reason اسم enum نصي). */
interface ReturnInvoiceListItem {
  returnInvoiceId: string;
  invoiceNumber: string;
  originalInvoiceNumber: string | null;
  cashierUsername: string;
  reason: string;
  totalAmount: number;
  totalRefundedAmount: number;
  createdAtUtc: string;
}

const RETURN_REASON_LABELS: Record<string, string> = {
  Defective: 'تالف/معيب',
  CustomerChangedMind: 'غيّر رأيه',
  WrongItem: 'صنف غلط',
  Expired: 'منتهي الصلاحية',
  Other: 'أخرى'
};

/** قيم ReturnReason بالسيرفر - كان السبب دايمًا "تالف" مهما كان السبب الحقيقي. */
const RETURN_REASON_OPTIONS = [
  { value: 2, label: RETURN_REASON_LABELS['CustomerChangedMind'] },
  { value: 1, label: RETURN_REASON_LABELS['Defective'] },
  { value: 3, label: RETURN_REASON_LABELS['WrongItem'] },
  { value: 4, label: RETURN_REASON_LABELS['Expired'] },
  { value: 5, label: RETURN_REASON_LABELS['Other'] }
];
const DEFAULT_RETURN_REASON = 2;

const RETURNS_PAGE_SIZE = 20;

interface ReturnLine {
  saleInvoiceItemId: string;
  productName: string;
  maxReturnable: number;
  unitPrice: number;
  quantity: number;
  soldQuantity: number;
  alreadyReturned: number;
  netLineTotal: number;
}

/** نفس معادلة SaleInvoice.ReturnValue بالباك إند: الفرق بين قيمة المرجَّع بعد العملية وقبلها من صافي السطر. */
function returnValue(line: ReturnLine): number {
  const valueOf = (returned: number) => returned >= line.soldQuantity
    ? line.netLineTotal
    : Math.round((line.netLineTotal * returned * 1000) / line.soldQuantity + 1e-7) / 1000;
  return roundMoney(valueOf(line.alreadyReturned + line.quantity) - valueOf(line.alreadyReturned));
}

/**
 * تدفّق الإرجاع: (1) دوّر عن الفاتورة الأصلية برقمها، (2) اختر الأصناف
 * والكميات المرتجعة (محدودة بـmaxReturnable = Quantity - QuantityReturned
 * لكل سطر، نفس القيد اللي الباك إند بيحرسه ذريًا)، (3) حدّد طريقة
 * الاسترجاع، (4) أرسل. الحد هون راحة تجربة بس — الحارس الفعلي دائمًا
 * بالباك إند (ISaleInvoiceOperations.TryRecordReturnedQuantityAsync).
 */
@Component({
  selector: 'app-returns',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './returns.component.html',
  styleUrl: './returns.component.css'
})
export class ReturnsComponent {
  private readonly returnsListRequest = latestRequest();
  private readonly searchRequest = latestRequest();
  private readonly invoiceRequest = latestRequest();
  readonly searchQuery = signal('');
  readonly searchResults = signal<SaleInvoiceListItemDto[]>([]);
  readonly searching = signal(false);
  readonly errorMessage = signal<string | null>(null);

  readonly selectedInvoice = signal<SaleInvoiceDetailDto | null>(null);
  readonly returnLines = signal<ReturnLine[]>([]);

  readonly paymentMethods = signal<PaymentMethodDto[]>([]);
  selectedPaymentMethodId = '';
  notes = '';
  readonly reasonOptions = RETURN_REASON_OPTIONS;
  reason = DEFAULT_RETURN_REASON;
  private readonly returnRequestId = new StableRequestId();

  readonly submitting = signal(false);
  readonly submitError = signal<string | null>(null);
  readonly successMessage = signal<string | null>(null);

  /** قائمة فواتير الإرجاع (تحت نموذج الإرجاع) - الأحدث أولًا. */
  readonly returnInvoices = signal<ReturnInvoiceListItem[]>([]);
  readonly returnsTotal = signal(0);
  readonly returnsPage = signal(1);
  readonly loadingReturns = signal(false);
  readonly returnsError = signal<string | null>(null);

  get returnsPageCount(): number {
    return Math.max(1, Math.ceil(this.returnsTotal() / RETURNS_PAGE_SIZE));
  }

  /** اختياري: الاختبارات بلا Router. "?search=SI-12" من كبسة تنبيه إرجاع بتدوّر عالفاتورة الأصلية فورًا. */
  private readonly route = inject(ActivatedRoute, { optional: true });

  constructor(private readonly apiClient: ApiClient) {
    this.loadPaymentMethods();
    this.loadReturnInvoices(1);
    const search = this.route?.snapshot.queryParamMap.get('search');
    if (search) {
      this.searchQuery.set(search);
      void this.search();
    }
  }

  reasonLabel(reason: string): string {
    return RETURN_REASON_LABELS[reason] ?? reason;
  }

  async loadReturnInvoices(page: number): Promise<void> {
    this.loadingReturns.set(true);
    this.returnsError.set(null);
    try {
      const result = await this.returnsListRequest.run(
        this.apiClient.get<PagedResult<ReturnInvoiceListItem>>(ApiController.Returns, ReturnsOperation.List, undefined, {
          pageNumber: page, pageSize: RETURNS_PAGE_SIZE
        })
      );
      this.returnInvoices.set(result.items);
      this.returnsTotal.set(result.totalCount);
      this.returnsPage.set(page);
    } catch (err) {
      if (isRequestCancelled(err)) return;
      this.returnsError.set('تعذّر تحميل فواتير الإرجاع.');
    } finally {
      this.loadingReturns.set(false);
    }
  }

  private async loadPaymentMethods(): Promise<void> {
    try {
      const methods = await firstValueFrom(
        this.apiClient.get<PaymentMethodDto[]>(ApiController.PaymentMethods, PaymentMethodsOperation.List)
      );
      this.paymentMethods.set(methods);
      if (methods.length > 0) {
        this.selectedPaymentMethodId = methods[0].id;
      }
    } catch {
      /* فشل تحميل طرق الدفع لا يمنع البحث عن فاتورة. */
    }
  }

  async search(): Promise<void> {
    const query = this.searchQuery().trim();
    if (!query) return;

    this.searching.set(true);
    this.errorMessage.set(null);
    this.selectedInvoice.set(null);

    try {
      const result = await this.searchRequest.run(
        this.apiClient.get<PagedResult<SaleInvoiceListItemDto>>(
          ApiController.Sales, SalesOperation.List, undefined, { search: query, pageSize: 10 }
        )
      );
      this.searchResults.set(result.items);
      if (result.items.length === 0) {
        this.errorMessage.set('لا توجد فاتورة بهذا الرقم.');
      }
    } catch (err) {
      if (isRequestCancelled(err)) return;
      this.errorMessage.set('تعذّر البحث عن الفاتورة.');
    } finally {
      this.searching.set(false);
    }
  }

  async selectInvoice(invoiceId: string): Promise<void> {
    this.errorMessage.set(null);
    this.successMessage.set(null);

    try {
      const invoice = await this.invoiceRequest.run(
        this.apiClient.get<SaleInvoiceDetailDto>(ApiController.Sales, SalesOperation.GetById, { id: invoiceId })
      );

      this.selectedInvoice.set(invoice);
      this.searchResults.set([]);

      this.returnLines.set(
        invoice.items
          .filter(i => i.quantity - i.quantityReturned > 0)
          .map(i => ({
            saleInvoiceItemId: i.saleInvoiceItemId,
            productName: i.productName,
            maxReturnable: i.quantity - i.quantityReturned,
            unitPrice: i.netLineTotal / i.quantity,
            quantity: 0,
            soldQuantity: i.quantity,
            alreadyReturned: i.quantityReturned,
            netLineTotal: i.netLineTotal
          }))
      );
    } catch (err) {
      if (isRequestCancelled(err)) return;
      this.errorMessage.set('تعذّر تحميل تفاصيل الفاتورة.');
    }
  }

  clearSelection(): void {
    this.selectedInvoice.set(null);
    this.returnLines.set([]);
    this.searchQuery.set('');
    this.searchResults.set([]);
  }

  lineRefund(line: ReturnLine): number {
    return returnValue(line);
  }

  get selectedTotal(): number {
    return roundMoney(this.returnLines().reduce((sum, l) => sum + returnValue(l), 0));
  }

  get hasAnySelectedQuantity(): boolean {
    return this.returnLines().some(l => l.quantity > 0);
  }

  /**
   * فاتورة مدفوعة بأكتر من طريقة: السيرفر ما بيرجّع بطريقة أكتر من اللي اندفع فيها، فالطريقة المختارة أول والباقي على غيرها.
   * فاتورة عليها دين: المرتجع بينزّل الدين أول (debtReduction)، وهون بيوصل اللي زاد بس.
   */
  refundSplit(total: number): { paymentMethodId: string; paymentMethodName: string; amount: number }[] {
    // كوبون غطّى الفاتورة كلها: البضاعة بترجع بلا أي مبلغ (دفعة بصفر بتنرفض).
    if (total === 0) return [];
    const selected = this.selectedPaymentMethodId;
    const methods = this.selectedInvoice()?.refundableByMethod ?? [];
    const available = roundMoney(methods.reduce((sum, m) => sum + m.amount, 0));
    if (total > available || !methods.some(m => m.paymentMethodId === selected)) {
      return [{ paymentMethodId: selected, paymentMethodName: '', amount: total }];
    }
    let left = total;
    return [...methods]
      .sort((a, b) => Number(b.paymentMethodId === selected) - Number(a.paymentMethodId === selected))
      .map(m => {
        const amount = Math.min(left, m.amount);
        left = roundMoney(left - amount);
        return { ...m, amount };
      })
      .filter(m => m.amount > 0);
  }

  /** قد إيش من المرتجع بينزل من دين الفاتورة بدل ما يطلع كاش. */
  debtReduction(total: number): number {
    return roundMoney(Math.min(total, this.selectedInvoice()?.remainingDebt ?? 0));
  }

  get cashRefundTotal(): number {
    return roundMoney(this.selectedTotal - this.debtReduction(this.selectedTotal));
  }

  get currentRefundSplit(): { paymentMethodId: string; paymentMethodName: string; amount: number }[] {
    return this.refundSplit(this.cashRefundTotal);
  }

  async submitReturn(): Promise<void> {
    const invoice = this.selectedInvoice();
    if (!invoice) return;

    const linesToReturn = this.returnLines().filter(l => l.quantity > 0);

    if (linesToReturn.length === 0) {
      this.submitError.set('حدّد كمية إرجاع لصنف واحد على الأقل.');
      return;
    }

    if (!this.selectedPaymentMethodId) {
      this.submitError.set('حدّد طريقة الاسترجاع.');
      return;
    }

    this.submitting.set(true);
    this.submitError.set(null);

    const returnTotal = roundMoney(linesToReturn.reduce((sum, l) => sum + returnValue(l), 0));

    const requestId = this.returnRequestId.for([
      // بلا السبب وطريقة الدفع: تغييرهم بعد ما ضاع الرد كان يسجّل إرجاع تاني.
      invoice.id, linesToReturn.map(l => [l.saleInvoiceItemId, l.quantity, l.alreadyReturned])
    ]);

    try {
      const saved = await firstValueFrom(
        this.apiClient.post<{ wasReplay?: boolean; totalRefundedAmount?: number } | null>(ApiController.Returns, ReturnsOperation.Process, {
          originalSaleInvoiceId: invoice.id,
          clientRequestId: requestId,
          reason: this.reason,
          notes: this.notes.trim() || null,
          items: linesToReturn.map(l => ({
            saleInvoiceItemId: l.saleInvoiceItemId,
            quantity: l.quantity
          })),
          refunds: this.refundSplit(roundMoney(returnTotal - this.debtReduction(returnTotal))).map((r, i) => ({
            paymentMethodId: r.paymentMethodId,
            amount: r.amount,
            externalReference: null,
            clientRequestId: i === 0 ? requestId : newRequestId()
          }))
        })
      );

      this.returnRequestId.done();
      this.reason = DEFAULT_RETURN_REASON;
      this.successMessage.set(saved?.wasReplay
        ? `هالإرجاع كان مسجّل من المحاولة اللي قبل (رجع للزبون ${(saved.totalRefundedAmount ?? 0).toFixed(3)}) - ما انسجّل مرة تانية.`
        : 'تم تسجيل الإرجاع بنجاح.');
      this.clearSelection();
      this.notes = '';
      this.loadReturnInvoices(1);
    } catch (err: unknown) {
      const message =
        err && typeof err === 'object' && 'error' in err
          ? (err as { error?: { detail?: string } }).error?.detail
          : null;
      this.submitError.set(message ?? 'تعذّر تسجيل الإرجاع.');
    } finally {
      this.submitting.set(false);
    }
  }
}
