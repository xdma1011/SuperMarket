import { Component, OnInit, signal, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { firstValueFrom, forkJoin } from 'rxjs';
import { ApiClient } from '../../core/api/api-client.service';
import { allPages } from '../../core/api/all-pages';
import { isRequestCancelled, latestRequest } from '../../core/api/latest-request';
import { ApiController } from '../../core/api/api-controller.enum';
import {
  ProductCategoriesOperation,
  ProductsOperation,
  BranchesOperation,
  UnitsOfMeasureOperation,
  PromotionsOperation
} from '../../core/api/operations';
import { ActivatedRoute } from '@angular/router';
import { searchFromRoute } from '../../shared/components/list-search/list-search.component';
import { PaginationComponent } from '../../shared/components/pagination/pagination.component';
import { BarcodeScannerComponent } from './barcode-scanner/barcode-scanner.component';
import { AuthService } from '../../core/services/auth.service';
import { BusinessTimeService } from '../../core/services/business-time.service';

interface CategoryDto {
  id: string;
  name: string;
  parentCategoryId: string | null;
}

interface ProductDto {
  id: string;
  name: string;
  categoryId: string;
  status: string;
  isBatchTracked: boolean;
  suggestedRetailPrice: number | null;
  expectedShelfLifeDays: number | null;
  isComplimentaryAllowed: boolean;
  createdAtUtc: string;
  // 28/9/2026: بقائمة دليل الأصناف - أول باركود، وسعر الفرع الفعلي والرصيد للفرع المختار (null = مش مربوط بالفرع).
  primaryBarcode?: string | null;
  barcodeCount?: number;
  branchSellingPrice?: number | null;
  isAvailableAtBranch?: boolean | null;
  stockOnHand?: number | null;
}

interface ProductUnitDto {
  id: string;
  unitName: string;
  conversionFactorToBase: number;
  isBaseUnit: boolean;
  barcodeValue: string | null;
  /** باركودات إضافية لنفس الوحدة (نسخ بلدان/موزّعين مختلفين) - الأساسي هو barcodeValue. */
  extraBarcodes?: { id: string; value: string }[] | null;
}

interface ProductBranchItemDto {
  productBranchId: string;
  branchId: string;
  branchName: string;
  sellingPrice: number;
  minimumStock: number | null;
  maximumStock: number | null;
  isAvailableForSale: boolean;
}

interface BranchDto {
  id: string;
  name: string;
}

interface PromotionBranchDto {
  promotionBranchId: string;
  branchId: string;
  branchName: string;
  isActive: boolean;
}

interface ProductPromotionDto {
  promotionId: string;
  title: string;
  bundleQuantity: number;
  bundlePrice: number;
  maxQuantityPerInvoice: number | null;
  startAtUtc: string;
  endAtUtc: string;
  branches: PromotionBranchDto[];
}

interface UnitOfMeasureDto {
  id: string;
  name: string;
  isActive: boolean;
}

interface PagedResult<T> {
  items: T[];
  totalCount: number;
}

type Tab = 'products' | 'categories';

/**
 * آخر صفحة من دفعة Edit — نفس نمط المستخدمين/الموردين بالضبط، بس
 * بنموذجين منفصلين (منتج، تصنيف) بدل واحد، لأن الكيانين مختلفين كليًا.
 */
@Component({
  selector: 'app-catalog',
  standalone: true,
  imports: [CommonModule, FormsModule, PaginationComponent, BarcodeScannerComponent],
  templateUrl: './catalog.component.html',
  styleUrl: './catalog.component.css'
})
export class CatalogComponent implements OnInit {
  private readonly lookupsRequest = latestRequest();
  private readonly listRequest = latestRequest();
  private readonly promotionsRequest = latestRequest();
  private readonly branchesRequest = latestRequest();
  private readonly unitsRequest = latestRequest();
  private readonly auth = inject(AuthService);
  private readonly route = inject(ActivatedRoute, { optional: true });
  private readonly businessTime = inject(BusinessTimeService);

  readonly activeTab = signal<Tab>('products');

  readonly products = signal<ProductDto[]>([]);
  readonly productsTotalCount = signal(0);
  readonly productsPageNumber = signal(1);
  readonly productsPageSize = signal(20);
  readonly categories = signal<CategoryDto[]>([]);
  readonly loading = signal(true);
  readonly errorMessage = signal<string | null>(null);

  readonly productFormOpen = signal(false);
  readonly isEditingProduct = signal(false);
  readonly categoryFormOpen = signal(false);
  readonly isEditingCategory = signal(false);
  readonly submitting = signal(false);
  readonly formError = signal<string | null>(null);

  editingProductId = '';
  productName = '';
  productCategoryId = '';
  productPrice: number | null = null;
  productExpectedShelfLifeDays: number | null = null;
  productIsBatchTracked = false;
  baseUnitName = '';
  baseUnitBarcode = '';

  editingCategoryId = '';
  categoryName = '';

  readonly scannerOpen = signal(false);
  readonly scanFoundProduct = signal<{ productId: string; productName: string; categoryName: string } | null>(null);

  /** يفرّق بين سياقي استخدام الماسح: 'newProduct' (الزر العام بأعلى الصفحة) أو 'addUnit' (داخل نموذج تعديل منتج). */
  private scanMode: 'newProduct' | 'addUnit' = 'newProduct';

  // === قسم إدارة الوحدات (داخل نموذج تعديل منتج فقط) ===
  readonly productUnits = signal<ProductUnitDto[]>([]);
  readonly addUnitFormOpen = signal(false);
  readonly addUnitSubmitting = signal(false);
  readonly addUnitError = signal<string | null>(null);
  newUnitName = '';
  newUnitConversionFactor: number | null = null;
  newUnitBarcode = '';

  // === قسم إدارة الفروع والأسعار (داخل نموذج تعديل منتج فقط) - كانت
  // ناقصة كليًا، وهي أساسية: منتج بلا سعر بفرع = غير مرئي للكاشير إطلاقًا.
  readonly productBranches = signal<ProductBranchItemDto[]>([]);
  readonly branches = signal<BranchDto[]>([]);
  readonly addBranchFormOpen = signal(false);
  readonly addBranchSubmitting = signal(false);
  readonly addBranchError = signal<string | null>(null);
  readonly togglingBranchAvailabilityId = signal<string | null>(null);
  newBranchId = '';

  /** قائمة المنتجات: بحث بالاسم/الباركود، والفرع اللي بينعرض سعره ورصيده. */
  productSearch = searchFromRoute();
  listBranchId = '';
  private productSearchHandle: ReturnType<typeof setTimeout> | null = null;
  newBranchPrice: number | null = null;

  /** مرجع موحَّد لأسماء الوحدات - كانت الحقول (baseUnitName/newUnitName) نص حر بلا أي قائمة، راجع UnitOfMeasure.cs بالباك إند. */
  readonly unitsOfMeasure = signal<UnitOfMeasureDto[]>([]);

  // === قسم إدارة العروض (داخل نموذج تعديل منتج فقط) - عرض كمية تلقائي
  // (N بسعر كذا)، يُحسب سيرفر-سايد وقت البيع، راجع Promotion.cs بالباك إند.
  readonly productPromotions = signal<ProductPromotionDto[]>([]);
  readonly addPromotionFormOpen = signal(false);
  readonly addPromotionSubmitting = signal(false);
  readonly addPromotionError = signal<string | null>(null);
  readonly togglingPromotionBranchId = signal<string | null>(null);
  newPromotionTitle = '';
  newPromotionBundleQuantity: number | null = null;
  newPromotionBundlePrice: number | null = null;
  newPromotionMaxQuantityPerInvoice: number | null = null;
  newPromotionStartDate = '';
  newPromotionEndDate = '';

  constructor(private readonly apiClient: ApiClient) {}

  ngOnInit(): void {
    if (this.route?.snapshot?.queryParamMap?.get('tab') === 'categories') this.activeTab.set('categories');
    this.loadAll();
  }

  setTab(tab: Tab): void {
    this.activeTab.set(tab);
  }

  onProductsPageChanged(event: { pageNumber: number; pageSize: number }): void {
    this.productsPageNumber.set(event.pageNumber);
    this.productsPageSize.set(event.pageSize);
    void this.loadProducts();
  }

  /** بحث دليل الأصناف (بالاسم أو الباركود) - بعد ما يوقف كتابة 300ms، من أول صفحة. */
  onProductSearchChanged(): void {
    if (this.productSearchHandle) clearTimeout(this.productSearchHandle);
    this.productSearchHandle = setTimeout(() => {
      this.productsPageNumber.set(1);
      void this.loadProducts();
    }, 300);
  }

  onListBranchChanged(): void {
    void this.loadProducts();
  }

  statusLabel(status: string): string {
    switch (status) {
      case 'Active': return 'فعّال';
      case 'Inactive': return 'موقوف';
      case 'Discontinued': return 'متوقف نهائيًا';
      case 'PendingApproval': return 'بانتظار موافقة';
      default: return status;
    }
  }

  async loadProducts(): Promise<void> {
    const params: Record<string, string | number> = {
      pageNumber: this.productsPageNumber(),
      pageSize: this.productsPageSize()
    };
    if (this.productSearch.trim()) params['search'] = this.productSearch.trim();
    if (this.listBranchId) params['branchId'] = this.listBranchId;
    try {
      const result = await this.listRequest.run(this.apiClient.get<PagedResult<ProductDto>>(
        ApiController.Products, ProductsOperation.List, undefined, params));
      this.products.set(result.items);
      this.productsTotalCount.set(result.totalCount);
    } catch (err) {
      if (isRequestCancelled(err)) return;
      this.errorMessage.set('تعذّر تحميل المنتجات.');
    }
  }

  categoryNameOf(id: string): string {
    return this.categories().find(c => c.id === id)?.name ?? '—';
  }

  private async loadAll(): Promise<void> {
    this.loading.set(true);
    this.errorMessage.set(null);

    try {
      const [categoriesResult, branchesResult, unitsOfMeasureResult] = await this.lookupsRequest.run(forkJoin([
        allPages<PagedResult<CategoryDto>>(this.apiClient, ApiController.ProductCategories, ProductCategoriesOperation.List),
        allPages<PagedResult<BranchDto>>(this.apiClient, ApiController.Branches, BranchesOperation.List),
        this.apiClient.get<UnitOfMeasureDto[]>(ApiController.UnitsOfMeasure, UnitsOfMeasureOperation.List, undefined, { activeOnly: true })
      ]));

      this.categories.set(categoriesResult.items);
      this.branches.set(branchesResult.items);
      this.unitsOfMeasure.set(unitsOfMeasureResult);

      if (categoriesResult.items.length > 0 && !this.productCategoryId) {
        this.productCategoryId = categoriesResult.items[0].id;
      }
      if (branchesResult.items.length > 0 && !this.newBranchId) {
        this.newBranchId = this.auth.defaultBranchId(branchesResult.items);
      }
      if (branchesResult.items.length > 0 && !this.listBranchId) {
        this.listBranchId = this.auth.defaultBranchId(branchesResult.items);
      }
      await this.loadProducts();
    } catch (err) {
      if (isRequestCancelled(err)) return;
      this.errorMessage.set('تعذّر تحميل دليل الأصناف.');
    } finally {
      this.loading.set(false);
    }
  }

  // === المنتج ===

  openCreateProductForm(): void {
    this.isEditingProduct.set(false);
    this.productFormOpen.set(true);
    this.formError.set(null);
    this.baseUnitName = this.unitsOfMeasure().length > 0 ? this.unitsOfMeasure()[0].name : '';
  }

  openEditProductForm(product: ProductDto): void {
    this.isEditingProduct.set(true);
    this.editingProductId = product.id;
    this.productName = product.name;
    this.productCategoryId = product.categoryId;
    this.productPrice = product.suggestedRetailPrice;
    this.productExpectedShelfLifeDays = product.expectedShelfLifeDays;
    this.productFormOpen.set(true);
    this.formError.set(null);
    this.addUnitFormOpen.set(false);
    this.loadProductUnits(product.id);
    this.loadProductBranches(product.id);
    this.loadProductPromotions(product.id);
  }

  private async loadProductPromotions(productId: string): Promise<void> {
    try {
      const promotions = await this.promotionsRequest.run(
        this.apiClient.get<ProductPromotionDto[]>(ApiController.Products, ProductsOperation.GetPromotions, { productId })
      );
      this.productPromotions.set(promotions);
    } catch (err) {
      if (isRequestCancelled(err)) return;
      this.productPromotions.set([]);
    }
  }

  private async loadProductBranches(productId: string): Promise<void> {
    try {
      const branches = await this.branchesRequest.run(
        this.apiClient.get<ProductBranchItemDto[]>(ApiController.Products, ProductsOperation.GetBranches, { productId })
      );
      this.productBranches.set(branches);
    } catch (err) {
      if (isRequestCancelled(err)) return;
      this.productBranches.set([]);
    }
  }

  private async loadProductUnits(productId: string): Promise<void> {
    try {
      const units = await this.unitsRequest.run(
        this.apiClient.get<ProductUnitDto[]>(ApiController.Products, ProductsOperation.GetUnits, { productId })
      );
      this.productUnits.set(units);
    } catch (err) {
      if (isRequestCancelled(err)) return;
      this.productUnits.set([]);
    }
  }

  closeProductForm(): void {
    this.productFormOpen.set(false);
    this.editingProductId = '';
    this.productName = '';
    this.productPrice = null;
    this.productExpectedShelfLifeDays = null;
    this.productIsBatchTracked = false;
    this.baseUnitName = '';
    this.baseUnitBarcode = '';
    this.productUnits.set([]);
    this.addUnitFormOpen.set(false);
    this.newUnitName = '';
    this.newUnitConversionFactor = null;
    this.newUnitBarcode = '';
    this.productBranches.set([]);
    this.addBranchFormOpen.set(false);
    this.newBranchPrice = null;
    this.editingUnitBarcodeId = '';
    this.editingUnitBarcodeValue = '';
    this.editingBranchPriceId = '';
    this.editingBranchPriceValue = null;
    this.branchPriceMessage.set(null);
    this.productPromotions.set([]);
    this.addPromotionFormOpen.set(false);
    this.addPromotionError.set(null);
    this.newPromotionTitle = '';
    this.newPromotionBundleQuantity = null;
    this.newPromotionBundlePrice = null;
    this.newPromotionMaxQuantityPerInvoice = null;
    this.newPromotionStartDate = '';
    this.newPromotionEndDate = '';
  }

  async submitProduct(): Promise<void> {
    if (!this.productName.trim() || !this.productCategoryId) {
      this.formError.set('عبّي كل الحقول المطلوبة.');
      return;
    }
    if (!this.isEditingProduct() && !this.baseUnitName.trim()) {
      this.formError.set('الوحدة الأساسية مطلوبة عند الإنشاء.');
      return;
    }

    this.submitting.set(true);
    this.formError.set(null);

    try {
      if (this.isEditingProduct()) {
        await firstValueFrom(
          this.apiClient.put(ApiController.Products, ProductsOperation.Update, {
            name: this.productName.trim(),
            categoryId: this.productCategoryId,
            suggestedRetailPrice: this.productPrice,
            expectedShelfLifeDays: this.productExpectedShelfLifeDays
          }, { productId: this.editingProductId })
        );
      } else {
        await firstValueFrom(
          this.apiClient.post(ApiController.Products, ProductsOperation.Create, {
            name: this.productName.trim(),
            description: null,
            categoryId: this.productCategoryId,
            isBatchTracked: this.productIsBatchTracked,
            suggestedRetailPrice: this.productPrice,
            expectedShelfLifeDays: this.productExpectedShelfLifeDays,
            units: [{ unitName: this.baseUnitName.trim(), conversionFactorToBase: 1, isBaseUnit: true }],
            barcodes: this.baseUnitBarcode.trim()
              ? [{ barcodeValue: this.baseUnitBarcode.trim(), unitName: this.baseUnitName.trim() }]
              : []
          })
        );
      }

      this.closeProductForm();
      await this.loadAll();
    } catch {
      this.formError.set(this.isEditingProduct() ? 'تعذّر تعديل المنتج.' : 'تعذّر إنشاء المنتج.');
    } finally {
      this.submitting.set(false);
    }
  }

  // === التصنيف ===

  openCreateCategoryForm(): void {
    this.isEditingCategory.set(false);
    this.categoryFormOpen.set(true);
    this.formError.set(null);
  }

  openEditCategoryForm(category: CategoryDto): void {
    this.isEditingCategory.set(true);
    this.editingCategoryId = category.id;
    this.categoryName = category.name;
    this.categoryFormOpen.set(true);
    this.formError.set(null);
  }

  closeCategoryForm(): void {
    this.categoryFormOpen.set(false);
    this.editingCategoryId = '';
    this.categoryName = '';
  }

  async submitCategory(): Promise<void> {
    if (!this.categoryName.trim()) {
      this.formError.set('اسم التصنيف مطلوب.');
      return;
    }

    this.submitting.set(true);
    this.formError.set(null);

    try {
      if (this.isEditingCategory()) {
        await firstValueFrom(
          this.apiClient.put(ApiController.ProductCategories, ProductCategoriesOperation.Update, {
            name: this.categoryName.trim()
          }, { categoryId: this.editingCategoryId })
        );
      } else {
        await firstValueFrom(
          this.apiClient.post(ApiController.ProductCategories, ProductCategoriesOperation.Create, {
            name: this.categoryName.trim(),
            parentCategoryId: null
          })
        );
      }

      this.closeCategoryForm();
      await this.loadAll();
    } catch {
      this.formError.set(this.isEditingCategory() ? 'تعذّر تعديل التصنيف.' : 'تعذّر إنشاء التصنيف.');
    } finally {
      this.submitting.set(false);
    }
  }

  async toggleComplimentaryAllowed(product: ProductDto): Promise<void> {
    const newValue = !product.isComplimentaryAllowed;

    try {
      await firstValueFrom(
        this.apiClient.post(
          ApiController.Products,
          ProductsOperation.SetComplimentaryAllowed,
          { allowed: newValue },
          { productId: product.id }
        )
      );
      product.isComplimentaryAllowed = newValue;
    } catch {
      this.errorMessage.set(`تعذّر تحديث "${product.name}".`);
    }
  }

  // === مسح الباركود بالكاميرا ===

  openScanner(mode: 'newProduct' | 'addUnit' = 'newProduct'): void {
    this.scanMode = mode;
    this.scanFoundProduct.set(null);
    this.scannerOpen.set(true);
  }

  closeScanner(): void {
    this.scannerOpen.set(false);
  }

  /**
   * سياق "منتج جديد": امسح أول، نتحقق فورًا هل موجود، نفتح نموذج جاهز.
   * سياق "إضافة وحدة" (داخل نموذج تعديل منتج موجود): نفس التحقق، بس
   * لو موجود بمنتج *آخر*، نوريه بوضوح ("مسجَّل أصلًا لمنتج آخر") بدل ما
   * نخلي الطلب يترفض بصمت بـ409 وقت الحفظ. لو مش موجود، نعبّي حقل
   * الباركود بنموذج إضافة الوحدة مباشرة.
   */
  async onBarcodeScanned(barcodeValue: string): Promise<void> {
    this.scannerOpen.set(false);

    if (this.scanMode === 'addUnit') {
      try {
        const existing = await firstValueFrom(
          this.apiClient.get<{ productId: string; productName: string; categoryName: string }>(
            ApiController.Products, ProductsOperation.GetByBarcode, { barcodeValue }
          )
        );
        this.addUnitError.set(`هذا الباركود مسجَّل أصلًا لمنتج آخر: "${existing.productName}".`);
      } catch {
        // 404 = باركود جديد، المسار الطبيعي.
        this.newUnitBarcode = barcodeValue;
        this.addUnitError.set(null);
      }
      return;
    }

    try {
      const existing = await firstValueFrom(
        this.apiClient.get<{ productId: string; productName: string; categoryName: string }>(
          ApiController.Products, ProductsOperation.GetByBarcode, { barcodeValue }
        )
      );
      this.scanFoundProduct.set(existing);
    } catch {
      this.openCreateProductForm();
      this.baseUnitBarcode = barcodeValue;
    }
  }

  closeFoundProductNotice(): void {
    this.scanFoundProduct.set(null);
  }

  // === إدارة الوحدات (داخل نموذج تعديل منتج) ===

  openAddUnitForm(): void {
    this.addUnitFormOpen.set(true);
    this.addUnitError.set(null);
    this.newUnitName = this.unitsOfMeasure().length > 0 ? this.unitsOfMeasure()[0].name : '';
    this.newUnitConversionFactor = null;
    this.newUnitBarcode = '';
  }

  closeAddUnitForm(): void {
    this.addUnitFormOpen.set(false);
  }

  async submitNewUnit(): Promise<void> {
    if (!this.newUnitName.trim() || !this.newUnitConversionFactor || this.newUnitConversionFactor <= 0) {
      this.addUnitError.set('اسم الوحدة ومعامل تحويل موجب مطلوبان.');
      return;
    }

    this.addUnitSubmitting.set(true);
    this.addUnitError.set(null);

    try {
      await firstValueFrom(
        this.apiClient.post(ApiController.Products, ProductsOperation.AddUnit, {
          unitName: this.newUnitName.trim(),
          conversionFactorToBase: this.newUnitConversionFactor,
          barcodeValue: this.newUnitBarcode.trim() || null
        }, { productId: this.editingProductId })
      );

      this.addUnitFormOpen.set(false);
      await this.loadProductUnits(this.editingProductId);
    } catch (err: unknown) {
      const message =
        err && typeof err === 'object' && 'error' in err
          ? (err as { error?: { detail?: string } }).error?.detail
          : null;
      this.addUnitError.set(message ?? 'تعذّر إضافة الوحدة.');
    } finally {
      this.addUnitSubmitting.set(false);
    }
  }

  // === تعديل باركود وحدة موجودة (كانت غير قابلة للعرض/التعديل بعد الإنشاء) ===

  editingUnitBarcodeId = '';
  editingUnitBarcodeValue = '';
  readonly unitBarcodeSaving = signal(false);
  readonly unitBarcodeError = signal<string | null>(null);

  startEditUnitBarcode(unit: ProductUnitDto): void {
    this.editingUnitBarcodeId = unit.id;
    this.editingUnitBarcodeValue = unit.barcodeValue ?? '';
    this.unitBarcodeError.set(null);
  }

  cancelEditUnitBarcode(): void {
    this.editingUnitBarcodeId = '';
    this.editingUnitBarcodeValue = '';
  }

  async saveUnitBarcode(unit: ProductUnitDto): Promise<void> {
    this.unitBarcodeSaving.set(true);
    this.unitBarcodeError.set(null);

    try {
      await firstValueFrom(
        this.apiClient.put(ApiController.Products, ProductsOperation.UpdateUnitBarcode, {
          barcodeValue: this.editingUnitBarcodeValue.trim() || null
        }, { productId: this.editingProductId, unitId: unit.id })
      );

      this.editingUnitBarcodeId = '';
      await this.loadProductUnits(this.editingProductId);
    } catch (err: unknown) {
      const message =
        err && typeof err === 'object' && 'error' in err
          ? (err as { error?: { detail?: string } }).error?.detail
          : null;
      this.unitBarcodeError.set(message ?? 'تعذّر تحديث الباركود.');
    } finally {
      this.unitBarcodeSaving.set(false);
    }
  }

  // === باركودات إضافية لنفس الوحدة (نفس الصنف من دول/موزّعين مختلفين = باركودات مختلفة، نفس السعر والمخزون والعروض) ===

  /** مفتاح الوحدة -> قيمة الباركود الجديد المكتوبة بحقل الإضافة. */
  extraBarcodeInputs: Record<string, string> = {};
  readonly extraBarcodeSaving = signal(false);

  async addExtraBarcode(unit: ProductUnitDto): Promise<void> {
    const value = (this.extraBarcodeInputs[unit.id] ?? '').trim();
    if (!value) {
      this.unitBarcodeError.set('اكتب الباركود أو امسحه أول.');
      return;
    }

    this.extraBarcodeSaving.set(true);
    this.unitBarcodeError.set(null);
    try {
      await firstValueFrom(
        this.apiClient.post(ApiController.Products, ProductsOperation.AddUnitBarcode, { barcodeValue: value },
          { productId: this.editingProductId, unitId: unit.id })
      );
      this.extraBarcodeInputs[unit.id] = '';
      await this.loadProductUnits(this.editingProductId);
    } catch (err: unknown) {
      const message =
        err && typeof err === 'object' && 'error' in err
          ? (err as { error?: { detail?: string } }).error?.detail
          : null;
      this.unitBarcodeError.set(message ?? 'تعذّرت إضافة الباركود.');
    } finally {
      this.extraBarcodeSaving.set(false);
    }
  }

  async removeExtraBarcode(barcodeId: string): Promise<void> {
    this.extraBarcodeSaving.set(true);
    this.unitBarcodeError.set(null);
    try {
      await firstValueFrom(
        this.apiClient.delete(ApiController.Products, ProductsOperation.RemoveBarcode,
          { productId: this.editingProductId, barcodeId })
      );
      await this.loadProductUnits(this.editingProductId);
    } catch {
      this.unitBarcodeError.set('تعذّر حذف الباركود.');
    } finally {
      this.extraBarcodeSaving.set(false);
    }
  }

  // === إدارة الفروع والأسعار ===

  /** الفروع المتاحة للإضافة = كل الفروع ناقص اللي أصلًا مربوط فيهم المنتج - لا تكرار. */
  get availableBranchesToAdd(): BranchDto[] {
    const existingIds = new Set(this.productBranches().map(pb => pb.branchId));
    return this.branches().filter(b => !existingIds.has(b.id));
  }

  openAddBranchForm(): void {
    this.addBranchFormOpen.set(true);
    this.addBranchError.set(null);
    const available = this.availableBranchesToAdd;
    this.newBranchId = available.length > 0 ? available[0].id : '';
    this.newBranchPrice = null;
  }

  closeAddBranchForm(): void {
    this.addBranchFormOpen.set(false);
  }

  async submitNewBranch(): Promise<void> {
    if (!this.newBranchId || this.newBranchPrice === null || this.newBranchPrice < 0) {
      this.addBranchError.set('اختر فرع وسعر بيع صالح (صفر أو أكتر).');
      return;
    }

    this.addBranchSubmitting.set(true);
    this.addBranchError.set(null);

    try {
      await firstValueFrom(
        this.apiClient.post(ApiController.Products, ProductsOperation.AddBranch, {
          branchId: this.newBranchId,
          sellingPrice: this.newBranchPrice,
          minimumStock: null,
          maximumStock: null
        }, { productId: this.editingProductId })
      );

      this.addBranchFormOpen.set(false);
      await this.loadProductBranches(this.editingProductId);
    } catch (err: unknown) {
      const message =
        err && typeof err === 'object' && 'error' in err
          ? (err as { error?: { detail?: string } }).error?.detail
          : null;
      this.addBranchError.set(message ?? 'تعذّر إضافة الفرع.');
    } finally {
      this.addBranchSubmitting.set(false);
    }
  }

  /**
   * كانت مفقودة كليًا — IsAvailableForSale موجود بالـDomain من البداية
   * (ProductBranch.MakeAvailable/MakeUnavailable)، بس ولا endpoint كان
   * يستدعيهما، فتعطيل بيع منتج بفرع معيّن ما كان ممكن إلا بـSQL مباشر.
   * هذا بالضبط سبب خطأ "Sale.ProductNotActive" الغامض بالكاشير بلا أي
   * أثر يشرحه بالواجهة.
   */
  async toggleBranchAvailability(branch: ProductBranchItemDto): Promise<void> {
    this.togglingBranchAvailabilityId.set(branch.productBranchId);
    this.addBranchError.set(null);

    try {
      await firstValueFrom(
        this.apiClient.post(ApiController.Products, ProductsOperation.SetBranchAvailability, {
          isAvailableForSale: !branch.isAvailableForSale
        }, { productId: this.editingProductId, productBranchId: branch.productBranchId })
      );
      await this.loadProductBranches(this.editingProductId);
    } catch {
      this.addBranchError.set('تعذّر تغيير حالة توفّر المنتج بهذا الفرع.');
    } finally {
      this.togglingBranchAvailabilityId.set(null);
    }
  }

  // === تعديل سعر البيع بفرع - سماح بثلاث مستويات (راجع PriceChangeRequest.cs
  // بالباك إند): مباشر (يتغيّر فورًا)، أو طلب بانتظار موافقة (يظهر بصفحة
  // "طلبات تعديل السعر")، أو منع مطلق (403 - ولا واحد من الحالتين). ===

  editingBranchPriceId = '';
  editingBranchPriceValue: number | null = null;
  readonly branchPriceSaving = signal(false);
  readonly branchPriceError = signal<string | null>(null);
  readonly branchPriceMessage = signal<string | null>(null);

  startEditBranchPrice(branch: ProductBranchItemDto): void {
    this.editingBranchPriceId = branch.productBranchId;
    this.editingBranchPriceValue = branch.sellingPrice;
    this.branchPriceError.set(null);
    this.branchPriceMessage.set(null);
  }

  cancelEditBranchPrice(): void {
    this.editingBranchPriceId = '';
    this.editingBranchPriceValue = null;
  }

  async saveBranchPrice(branch: ProductBranchItemDto): Promise<void> {
    if (this.editingBranchPriceValue === null || this.editingBranchPriceValue < 0) {
      this.branchPriceError.set('السعر يجب أن يكون رقمًا موجبًا أو صفرًا.');
      return;
    }

    this.branchPriceSaving.set(true);
    this.branchPriceError.set(null);
    this.branchPriceMessage.set(null);

    try {
      const result = await firstValueFrom(
        this.apiClient.post<{ applied: boolean }>(ApiController.Products, ProductsOperation.RequestPriceChange, {
          requestedPrice: this.editingBranchPriceValue
        }, { productId: this.editingProductId, productBranchId: branch.productBranchId })
      );

      this.editingBranchPriceId = '';
      this.branchPriceMessage.set(
        result.applied ? 'تم تعديل السعر فورًا.' : 'أُرسل طلب تعديل السعر - بانتظار موافقة إدارية قبل ما يصير فعليًا.'
      );
      await this.loadProductBranches(this.editingProductId);
    } catch (err: unknown) {
      const message =
        err && typeof err === 'object' && 'error' in err
          ? (err as { error?: { detail?: string } }).error?.detail
          : null;
      this.branchPriceError.set(message ?? 'تعذّر إرسال تعديل السعر - قد لا تملك الصلاحية اللازمة.');
    } finally {
      this.branchPriceSaving.set(false);
    }
  }

  // === إدارة العروض (عرض كمية تلقائي - "N بسعر كذا") ===

  openAddPromotionForm(): void {
    this.addPromotionFormOpen.set(true);
    this.addPromotionError.set(null);
    this.newPromotionTitle = '';
    this.newPromotionBundleQuantity = null;
    this.newPromotionBundlePrice = null;
    this.newPromotionMaxQuantityPerInvoice = null;

    const today = new Date();
    const inMonth = new Date(today);
    inMonth.setMonth(inMonth.getMonth() + 1);
    this.newPromotionStartDate = this.businessTime.localDate(today);
    this.newPromotionEndDate = this.businessTime.localDate(inMonth);
  }

  closeAddPromotionForm(): void {
    this.addPromotionFormOpen.set(false);
  }

  async submitNewPromotion(): Promise<void> {
    if (
      !this.newPromotionTitle.trim() ||
      !this.newPromotionBundleQuantity ||
      this.newPromotionBundleQuantity <= 0 ||
      this.newPromotionBundlePrice === null ||
      this.newPromotionBundlePrice < 0 ||
      !this.newPromotionStartDate ||
      !this.newPromotionEndDate
    ) {
      this.addPromotionError.set('عبّي العنوان والكمية والسعر وفترة الصلاحية بشكل صحيح.');
      return;
    }

    if (this.newPromotionEndDate <= this.newPromotionStartDate) {
      this.addPromotionError.set('تاريخ النهاية لازم يكون بعد تاريخ البداية.');
      return;
    }

    this.addPromotionSubmitting.set(true);
    this.addPromotionError.set(null);

    try {
      await firstValueFrom(
        this.apiClient.post(ApiController.Products, ProductsOperation.CreatePromotion, {
          title: this.newPromotionTitle.trim(),
          bundleQuantity: this.newPromotionBundleQuantity,
          bundlePrice: this.newPromotionBundlePrice,
          maxQuantityPerInvoice: this.newPromotionMaxQuantityPerInvoice,
          // أيام بتوقيت المحل (29/9/2026) - كانت نص ليل UTC (الساعة 3 الصبح بالأردن).
          startAtUtc: this.businessTime.dayStartUtc(this.newPromotionStartDate),
          endAtUtc: this.businessTime.dayEndUtc(this.newPromotionEndDate),
          branchIds: null
        }, { productId: this.editingProductId })
      );

      this.addPromotionFormOpen.set(false);
      await this.loadProductPromotions(this.editingProductId);
    } catch (err: unknown) {
      const message =
        err && typeof err === 'object' && 'error' in err
          ? (err as { error?: { detail?: string } }).error?.detail
          : null;
      this.addPromotionError.set(message ?? 'تعذّر إنشاء العرض.');
    } finally {
      this.addPromotionSubmitting.set(false);
    }
  }

  async togglePromotionBranchActive(promotion: ProductPromotionDto, branch: PromotionBranchDto): Promise<void> {
    this.togglingPromotionBranchId.set(branch.promotionBranchId);
    this.addPromotionError.set(null);

    try {
      await firstValueFrom(
        this.apiClient.post(ApiController.Promotions, PromotionsOperation.SetBranchActive, {
          isActive: !branch.isActive
        }, { promotionId: promotion.promotionId, branchId: branch.branchId })
      );
      await this.loadProductPromotions(this.editingProductId);
    } catch {
      this.addPromotionError.set('تعذّر تغيير حالة العرض بهذا الفرع.');
    } finally {
      this.togglingPromotionBranchId.set(null);
    }
  }

  isPromotionExpired(promotion: ProductPromotionDto): boolean {
    return new Date(promotion.endAtUtc).getTime() < Date.now();
  }
}
