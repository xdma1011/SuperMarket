import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { CommonModule } from '@angular/common';
import { DomSanitizer, SafeHtml } from '@angular/platform-browser';
import { FormsModule } from '@angular/forms';
import { Observable, firstValueFrom, forkJoin } from 'rxjs';
import { ApiClient } from '../../core/api/api-client.service';
import { StableRequestId, newRequestId } from '../../core/api/stable-request-id';
import { allPages } from '../../core/api/all-pages';
import { isRequestCancelled, latestRequest } from '../../core/api/latest-request';
import { ExportButtonsComponent } from '../../shared/components/export-buttons/export-buttons.component';
import { ReportTable } from '../../core/export/report-table';
import { ApiController } from '../../core/api/api-controller.enum';
import { PartnersOperation, UsersOperation } from '../../core/api/operations';
import { AuthService, PublicBranchDto } from '../../core/services/auth.service';
import { code39Svg } from '../../shared/utils/code39';

export type PartnersTab = 'partners' | 'statements' | 'withdrawals' | 'owner';

export interface PartnerDto {
  id: string;
  branchId: string;
  fullName: string;
  typeCode: number;
  typeTitle: string;
  userId: string | null;
  username: string | null;
  speculativeProfitPercent: number | null;
  isActive: boolean;
  notes: string | null;
  capitalBalance: number;
  sharesTotal: number;
  withdrawalsTotal: number;
  atCostDeductedTotal: number;
  currentBalance: number;
  /** رقم تلغرام الشريك لكود التحقق بالكاشير (29/9/2026). */
  telegramPhone?: string | null;
  /** الرقم مربوط فعليًا ببوت تلغرام (الشريك فتح البوت وشارك رقمه) - بدونه الكود ما بيوصل. */
  telegramLinked?: boolean;
  hasCashierBarcode?: boolean;
  cashierBarcodeIssuedAtUtc?: string | null;
  /** مجموع اللي انعاد استثماره من أرباحه برأس ماله (16/10/2026). */
  reinvestedTotal?: number;
}

/** معاينة إعادة الاستثمار (بلا كتابة): الرصيد ورأس المال والنسبة قبل/بعد. */
export interface ReinvestPreviewDto {
  partnerId: string;
  partnerName: string;
  amount: number;
  balanceBefore: number;
  balanceAfter: number;
  capitalBefore: number;
  capitalAfter: number;
  sharePercentBefore: number;
  sharePercentAfter: number;
  canReinvest: boolean;
  blockedReason: string | null;
}

/** إعادة استثمار سابقة وحالتها (منعكسة بتراجع أو فعّالة). */
export interface PartnerReinvestmentDto {
  id: string;
  partnerId: string;
  amount: number;
  occurredAtUtc: string;
  notes: string | null;
  recordedByName: string;
  isReversed: boolean;
  reversedAtUtc: string | null;
  reversalReason: string | null;
  reversedByName: string | null;
}

/** معاينة التراجع (بلا كتابة): الرصيد ورأس المال والنسبة قبل/بعد. */
export interface ReverseReinvestmentPreviewDto {
  reinvestmentId: string;
  partnerId: string;
  partnerName: string;
  amount: number;
  balanceBefore: number;
  balanceAfter: number;
  capitalBefore: number;
  capitalAfter: number;
  sharePercentBefore: number;
  sharePercentAfter: number;
  canReverse: boolean;
  blockedReason: string | null;
}

/** كرت الباركود بعد الإصدار - الأرقام بتبين هون مرة وحدة بس (السيرفر بيحفظ hash). */
export interface IssuedBarcodeCard {
  partnerName: string;
  barcode: string;
  svg: SafeHtml;
  rawSvg: string;
}

export interface PartnerStatementSummaryDto {
  id: string;
  year: number;
  month: number;
  netProfit: number;
  unallocatedAmount: number;
  generatedAtUtc: string;
  isAutomatic: boolean;
  partnerCount: number;
  /** بنود استُبعدت من الربح لأن ما إلها تكلفة معروفة - أكبر من صفر = الربح على الأغلب مبالغ فيه. */
  uncostedItemsCount?: number;
  /** الكشف صار قديم: انضاف شي بفترته بعد نزوله - لازم إعادة إصدار. */
  staleSinceUtc?: string | null;
  staleReason?: string | null;
}

export interface PartnerStatementDto extends PartnerStatementSummaryDto {
  branchName: string;
  lines: {
    partnerId: string;
    partnerName: string;
    typeCode: number;
    typeTitle: string;
    capitalBalance: number | null;
    sharePercent: number;
    shareAmount: number;
    /** للمضارب: خسارة الشهور السابقة اللي دخلت هالشهر ولسا ما اتغطت (ترحيل الخسارة). */
    lossCarriedIn?: number;
    /** للمضارب: اللي بضل بعد هالشهر وبيدخل الشهر الجاي. */
    lossCarriedOut?: number;
  }[];
}

export interface PartnerWithdrawalDto {
  id: string;
  partnerId: string;
  partnerName: string;
  amount: number;
  sourceCode: number;
  sourceTitle: string;
  occurredAtUtc: string;
  notes: string | null;
  recordedByName: string;
  paidByName: string | null;
  recordedAtCashier: boolean;
  /** سحب فوق رصيد الشريك (28/10/2026): رصيده قبل السحب، وعلامة مراجعة ومين راجعها. */
  balanceBefore?: number | null;
  needsReview?: boolean;
  reviewedByName?: string | null;
  reviewedAtUtc?: string | null;
}

export interface PartnerLedgerDto {
  partnerId: string;
  partnerName: string;
  currentBalance: number;
  entries: { occurredAtUtc: string; kindCode: string; kindTitle: string; description: string; amount: number; runningBalance: number }[];
}

export interface OwnerReceivableDto {
  branchId: string;
  branchName: string;
  ownerUserId: string;
  ownerName: string;
  balance: number;
  entries: { id: string; typeCode: number; typeTitle: string; amount: number; occurredAtUtc: string; sourceTitle: string | null; notes: string | null }[];
}

interface UserOption {
  userId: string;
  fullName: string;
  username: string;
}

/**
 * وحدة الشركاء (28/9/2026، قرارات صاحب المشروع بـCLAUDE.md): شركاء لكل فرع (رأس مال أو مضارب)، كشف شهري بينزل
 * تلقائيًا ببداية الشهر (وبينعاد إصداره يدويًا)، سحوبات من الصندوق أو "من جيبي"، و"مستحق لصاحب المحل".
 * رأس مال الشريك بينسجّل من صفحة المالية (حركة رأس مال مع اختيار الشريك).
 */
@Component({
  selector: 'app-partners',
  standalone: true,
  imports: [CommonModule, FormsModule, ExportButtonsComponent],
  templateUrl: './partners.component.html',
  styleUrl: './partners.component.css'
})
export class PartnersComponent implements OnInit {
  private readonly reloadRequest = latestRequest();
  private readonly ledgerRequest = latestRequest();
  private readonly statementRequest = latestRequest();
  private readonly reinvestPreviewRequest = latestRequest();
  private readonly reinvestmentsRequest = latestRequest();
  private readonly reversePreviewRequest = latestRequest();
  private readonly apiClient = inject(ApiClient);
  private readonly auth = inject(AuthService);
  /** اختياري: "?tab=withdrawals" من كبسة تنبيه سحب شريك. */
  private readonly route = inject(ActivatedRoute, { optional: true });

  readonly tab = signal<PartnersTab>('partners');
  readonly branches = signal<PublicBranchDto[]>([]);
  branchId = '';

  readonly errorMessage = signal<string | null>(null);
  readonly successMessage = signal<string | null>(null);
  readonly loading = signal(false);

  // الشركاء
  readonly partners = signal<PartnerDto[]>([]);
  readonly activePartners = computed(() => this.partners().filter(p => p.isActive));
  readonly users = signal<UserOption[]>([]);
  readonly partnerFormOpen = signal(false);
  editingPartnerId: string | null = null;
  formName = '';
  formType: 'Capital' | 'Speculative' = 'Capital';
  formUserId = '';
  formPercent: number | null = null;
  formNotes = '';
  formTelegramPhone = '';
  readonly issuedCard = signal<IssuedBarcodeCard | null>(null);
  private readonly sanitizer = inject(DomSanitizer);
  readonly ledger = signal<PartnerLedgerDto | null>(null);

  // إعادة استثمار الربح برأس المال (16/10/2026): معاينة ← كتابة اسم الشريك + كلمة السر ← تنفيذ. مفتاح عدم التكرار ثابت لحد ما تنجح.
  readonly reinvestTarget = signal<PartnerDto | null>(null);
  readonly reinvestPreview = signal<ReinvestPreviewDto | null>(null);
  readonly reinvestError = signal<string | null>(null);
  reinvestAmount: number | null = null;
  reinvestNotes = '';
  reinvestConfirmName = '';
  reinvestPassword = '';
  private reinvestRequestId = '';

  // سجل إعادات الاستثمار + التراجع الاحتياطي (20/10/2026): نفس حماية الإعادة (معاينة ← اسم الشريك + كلمة السر).
  readonly reinvestmentsPartner = signal<PartnerDto | null>(null);
  readonly reinvestments = signal<PartnerReinvestmentDto[]>([]);
  readonly reverseTarget = signal<PartnerReinvestmentDto | null>(null);
  readonly reversePreview = signal<ReverseReinvestmentPreviewDto | null>(null);
  readonly reverseError = signal<string | null>(null);
  reverseReason = '';
  reverseConfirmName = '';
  reversePassword = '';
  private reverseRequestId = '';

  // الكشوف
  readonly statements = signal<PartnerStatementSummaryDto[]>([]);
  readonly selectedStatement = signal<PartnerStatementDto | null>(null);
  statementMonth = PartnersComponent.previousMonthValue();

  // السحوبات
  readonly withdrawals = signal<PartnerWithdrawalDto[]>([]);
  withdrawalPartnerId = '';
  withdrawalAmount: number | null = null;
  withdrawalSource: 'Drawer' | 'OwnerPocket' = 'Drawer';
  withdrawalNotes = '';
  private readonly withdrawalRequestId = new StableRequestId();
  private readonly repayRequestId = new StableRequestId();

  // المستحق لصاحب المحل
  readonly receivables = signal<OwnerReceivableDto[]>([]);
  repayAmount: Record<string, number | null> = {};
  repaySource: Partial<Record<string, 'Drawer' | 'Outside'>> = {};

  readonly submitting = signal(false);

  static previousMonthValue(): string {
    const now = new Date();
    const d = new Date(now.getFullYear(), now.getMonth() - 1, 1);
    return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}`;
  }

  readonly statementExport = async (): Promise<ReportTable | string> => {
    const st = this.selectedStatement();
    if (!st) return 'افتح كشف أول.';
    const carried = st.lines.some(l => (l.lossCarriedIn ?? 0) > 0 || (l.lossCarriedOut ?? 0) > 0);
    return {
      title: `كشف الشركاء ${st.month}-${st.year}`,
      details: [
        `الفرع: ${st.branchName}`,
        ...(st.staleSinceUtc ? ['تنبيه: الكشف قديم، لازم إعادة إصدار قبل السحب'] : []),
        ...((st.uncostedItemsCount ?? 0) > 0 ? [`تنبيه: ${st.uncostedItemsCount} بند بلا تكلفة فعلية، فالربح تقدير مش حقيقة`] : [])
      ],
      totals: [{ label: 'صافي ربح الشهر', value: st.netProfit, type: 'currency' }, { label: 'غير موزَّع', value: st.unallocatedAmount, type: 'currency' }],
      columns: [
        { label: 'الشريك', type: 'text' }, { label: 'النوع', type: 'text' }, { label: 'متوسط رأس ماله بالشهر', type: 'currency', sum: true },
        { label: 'النسبة', type: 'percent' }, { label: 'النصيب', type: 'currency', sum: true },
        ...(carried ? [{ label: 'خسارة دخلت الشهر', type: 'currency' as const }, { label: 'خسارة بقيت للشهر الجاي', type: 'currency' as const }] : [])
      ],
      rows: st.lines.map(l => [l.partnerName, l.typeTitle, l.capitalBalance, l.sharePercent, l.shareAmount, ...(carried ? [l.lossCarriedIn ?? 0, l.lossCarriedOut ?? 0] : [])])
    };
  };

  async ngOnInit(): Promise<void> {
    const tab = this.route?.snapshot.queryParamMap.get('tab') as PartnersTab | null;
    if (tab && ['partners', 'statements', 'withdrawals', 'owner'].includes(tab)) this.tab.set(tab);
    try {
      const branches = await this.auth.getPublicBranches();
      this.branches.set(branches);
      this.branchId = this.auth.defaultBranchId(branches);
    } catch {
      this.branchId = this.auth.currentBranchId() ?? '';
    }
    await this.reloadAll();
  }

  setTab(tab: PartnersTab): void {
    this.tab.set(tab);
    this.clearMessages();
  }

  async onBranchChange(): Promise<void> {
    this.selectedStatement.set(null);
    this.ledger.set(null);
    await this.reloadAll();
  }

  async reloadAll(): Promise<void> {
    if (!this.branchId) return;
    this.loading.set(true);
    try {
      // آخر فرع مختار بس: أرصدة شركاء فرع تاني ما بتنزل فوق الشاشة لو ردّها تأخر.
      const { partners, statements, withdrawals, receivables } = await this.reloadRequest.run(forkJoin({
        partners: this.list<PartnerDto[]>(PartnersOperation.List),
        statements: this.list<PartnerStatementSummaryDto[]>(PartnersOperation.Statements),
        withdrawals: this.list<PartnerWithdrawalDto[]>(PartnersOperation.Withdrawals),
        receivables: this.list<OwnerReceivableDto[]>(PartnersOperation.OwnerReceivables)
      }));
      this.partners.set(partners);
      this.statements.set(statements);
      this.withdrawals.set(withdrawals);
      this.receivables.set(receivables);
      if (!this.withdrawalPartnerId || !partners.some(p => p.id === this.withdrawalPartnerId && p.isActive)) {
        this.withdrawalPartnerId = partners.find(p => p.isActive)?.id ?? '';
      }
    } catch (err) {
      if (isRequestCancelled(err)) return;
      this.errorMessage.set(this.errorDetail(err) ?? 'تعذّر تحميل بيانات الشركاء.');
    } finally {
      this.loading.set(false);
    }
  }

  private list<T>(operation: PartnersOperation): Observable<T> {
    return this.apiClient.get<T>(ApiController.Partners, operation, undefined, { branchId: this.branchId });
  }

  // ===== الشركاء =====

  async openPartnerForm(partner?: PartnerDto): Promise<void> {
    this.clearMessages();
    this.editingPartnerId = partner?.id ?? null;
    this.formName = partner?.fullName ?? '';
    this.formType = partner?.typeCode === 2 ? 'Speculative' : 'Capital';
    this.formUserId = partner?.userId ?? '';
    this.formPercent = partner?.speculativeProfitPercent ?? null;
    this.formNotes = partner?.notes ?? '';
    this.formTelegramPhone = partner?.telegramPhone ?? '';
    this.partnerFormOpen.set(true);
    if (this.users().length === 0) {
      try {
        const result = await firstValueFrom(
          allPages<{ items: UserOption[] }>(this.apiClient, ApiController.Users, UsersOperation.List)
        );
        this.users.set(result.items ?? []);
      } catch {
        this.users.set([]);
      }
    }
  }

  closePartnerForm(): void {
    this.partnerFormOpen.set(false);
  }

  async savePartner(): Promise<void> {
    if (!this.formName.trim()) {
      this.errorMessage.set('اكتب اسم الشريك.');
      return;
    }
    if (this.formType === 'Speculative' && (!this.formPercent || this.formPercent <= 0 || this.formPercent > 100)) {
      this.errorMessage.set('نسبة المضارب لازم تكون بين 0 و100.');
      return;
    }

    this.submitting.set(true);
    this.clearMessages();
    const body = {
      fullName: this.formName.trim(),
      userId: this.formUserId || null,
      speculativeProfitPercent: this.formType === 'Speculative' ? this.formPercent : null,
      notes: this.formNotes.trim() || null
    };
    const telegramPhone = this.formTelegramPhone.trim() || null;
    const previousTelegramPhone = this.partners().find(p => p.id === this.editingPartnerId)?.telegramPhone ?? null;
    try {
      let partnerId = this.editingPartnerId;
      if (partnerId) {
        await firstValueFrom(this.apiClient.put(ApiController.Partners, PartnersOperation.Update, body, { id: partnerId }));
      } else {
        const created = await firstValueFrom(
          this.apiClient.post<{ partnerId: string }>(ApiController.Partners, PartnersOperation.Create, { ...body, branchId: this.branchId, type: this.formType })
        );
        partnerId = created.partnerId;
        // انحفظ. لو رقم التلغرام انرفض وحفظ مرة تانية، بيعدّل نفس الشريك بدل ما يضيف واحد تاني.
        this.editingPartnerId = partnerId;
      }
      if (partnerId && telegramPhone !== previousTelegramPhone) {
        await firstValueFrom(this.apiClient.put(ApiController.Partners, PartnersOperation.TelegramPhone, { telegramPhone }, { id: partnerId }));
      }
      this.partnerFormOpen.set(false);
      this.successMessage.set('انحفظ الشريك.');
      await this.reloadAll();
    } catch (err) {
      this.errorMessage.set(this.errorDetail(err) ?? 'تعذّر حفظ الشريك.');
    } finally {
      this.submitting.set(false);
    }
  }

  async toggleActive(partner: PartnerDto): Promise<void> {
    const action = partner.isActive ? 'إيقاف' : 'تفعيل';
    if (!confirm(`${action} ${partner.fullName}؟ ${partner.isActive ? '(ما بياخد نصيب بالكشوف الجاية، ورصيده بيضل)' : ''}`)) return;
    this.clearMessages();
    try {
      await firstValueFrom(
        this.apiClient.post(ApiController.Partners, PartnersOperation.SetActive, { isActive: !partner.isActive }, { id: partner.id })
      );
      await this.reloadAll();
    } catch (err) {
      this.errorMessage.set(this.errorDetail(err) ?? `تعذّر ${action} الشريك.`);
    }
  }

  async openLedger(partner: PartnerDto): Promise<void> {
    this.clearMessages();
    try {
      this.ledger.set(await this.ledgerRequest.run(
        this.apiClient.get<PartnerLedgerDto>(ApiController.Partners, PartnersOperation.Ledger, { id: partner.id })
      ));
    } catch (err) {
      if (isRequestCancelled(err)) return;
      this.errorMessage.set(this.errorDetail(err) ?? 'تعذّر جلب كشف الحساب.');
    }
  }

  closeLedger(): void {
    this.ledger.set(null);
  }

  // ===== سجل إعادات الاستثمار والتراجع =====

  async openReinvestments(partner: PartnerDto): Promise<void> {
    this.clearMessages();
    this.reinvestmentsPartner.set(partner);
    this.reinvestments.set([]);
    await this.reloadReinvestments();
  }

  closeReinvestments(): void {
    this.reinvestmentsPartner.set(null);
    this.reinvestments.set([]);
    this.reinvestmentsRequest.cancel();
  }

  private async reloadReinvestments(): Promise<void> {
    const partner = this.reinvestmentsPartner();
    if (!partner) return;
    try {
      this.reinvestments.set(await this.reinvestmentsRequest.run(
        this.apiClient.get<PartnerReinvestmentDto[]>(ApiController.Partners, PartnersOperation.Reinvestments, { id: partner.id })
      ));
    } catch (err) {
      if (isRequestCancelled(err)) return;
      this.errorMessage.set(this.errorDetail(err) ?? 'تعذّر جلب إعادات الاستثمار.');
    }
  }

  async openReverse(item: PartnerReinvestmentDto): Promise<void> {
    this.reverseTarget.set(item);
    this.reversePreview.set(null);
    this.reverseError.set(null);
    this.reverseReason = '';
    this.reverseConfirmName = '';
    this.reversePassword = '';
    this.reverseRequestId = newRequestId();
    try {
      this.reversePreview.set(await this.reversePreviewRequest.run(
        this.apiClient.get<ReverseReinvestmentPreviewDto>(ApiController.Partners, PartnersOperation.ReverseReinvestmentPreview, { id: item.id })
      ));
    } catch (err) {
      if (isRequestCancelled(err)) return;
      this.reverseError.set(this.errorDetail(err) ?? 'تعذّرت المعاينة.');
    }
  }

  closeReverse(): void {
    this.reversePreviewRequest.cancel();
    this.reverseTarget.set(null);
    this.reversePreview.set(null);
    this.reversePassword = '';
    this.reverseConfirmName = '';
  }

  /** زر التراجع بيفتح بس لما المعاينة مسموحة + اسم الشريك بالضبط + كلمة سر. */
  reverseReady(): boolean {
    const partner = this.reinvestmentsPartner();
    const preview = this.reversePreview();
    if (!partner || !preview || !preview.canReverse || this.submitting()) return false;
    return this.reverseConfirmName.trim() === partner.fullName.trim() && this.reversePassword.length > 0;
  }

  async confirmReverse(): Promise<void> {
    const target = this.reverseTarget();
    const partner = this.reinvestmentsPartner();
    if (!target || !partner || !this.reverseReady()) return;

    this.submitting.set(true);
    this.reverseError.set(null);
    try {
      await firstValueFrom(this.apiClient.post(ApiController.Partners, PartnersOperation.ReverseReinvestment, {
        password: this.reversePassword,
        reason: this.reverseReason.trim() || null,
        clientRequestId: this.reverseRequestId
      }, { id: target.id }));
      this.closeReverse();
      this.successMessage.set(`انعمل تراجع عن إعادة استثمار ${target.amount.toFixed(3)} د.أ لـ${partner.fullName}.`);
      await this.reloadAll();
      const refreshed = this.partners().find(p => p.id === partner.id);
      if (refreshed) this.reinvestmentsPartner.set(refreshed);
      await this.reloadReinvestments();
    } catch (err) {
      // كلمة السر ما بتضل بالذاكرة؛ والمفتاح بيضل نفسه (لو الطلب نجح فعلًا وانقطع الرد، إعادة الإرسال ما بتكرر).
      this.reversePassword = '';
      this.reverseError.set(this.errorDetail(err) ?? 'تعذّر التراجع.');
    } finally {
      this.submitting.set(false);
    }
  }

  // ===== إعادة استثمار الربح برأس المال =====

  canReinvest(partner: PartnerDto): boolean {
    return partner.isActive && partner.typeCode === 1 && partner.currentBalance > 0;
  }

  openReinvest(partner: PartnerDto): void {
    this.clearMessages();
    this.reinvestTarget.set(partner);
    this.reinvestPreview.set(null);
    this.reinvestError.set(null);
    this.reinvestAmount = null;
    this.reinvestNotes = '';
    this.reinvestConfirmName = '';
    this.reinvestPassword = '';
    this.reinvestRequestId = newRequestId();
  }

  closeReinvest(): void {
    this.reinvestPreview.set(null);
    this.reinvestTarget.set(null);
    this.reinvestPassword = '';
    this.reinvestConfirmName = '';
    this.reinvestPreviewRequest.cancel();
  }

  /** "كل الرصيد": بيقرّب لتحت لأقرب 3 خانات عشان ما يتجاوز الرصيد. */
  async reinvestAll(): Promise<void> {
    const target = this.reinvestTarget();
    if (!target) return;
    this.reinvestAmount = Math.floor(target.currentBalance * 1000) / 1000;
    await this.loadReinvestPreview();
  }

  async loadReinvestPreview(): Promise<void> {
    const target = this.reinvestTarget();
    this.reinvestError.set(null);
    this.reinvestPreview.set(null);
    if (!target || !this.reinvestAmount || this.reinvestAmount <= 0) {
      this.reinvestPreviewRequest.cancel();
      return;
    }
    try {
      this.reinvestPreview.set(await this.reinvestPreviewRequest.run(
        this.apiClient.get<ReinvestPreviewDto>(ApiController.Partners, PartnersOperation.ReinvestPreview, { id: target.id }, { amount: this.reinvestAmount })
      ));
    } catch (err) {
      if (isRequestCancelled(err)) return;
      this.reinvestError.set(this.errorDetail(err) ?? 'تعذّرت المعاينة.');
    }
  }

  /** زر التنفيذ بيفتح بس لما: المعاينة لنفس المبلغ ومسموحة + اسم الشريك مكتوب بالحرف + كلمة سر مكتوبة. */
  reinvestReady(): boolean {
    const target = this.reinvestTarget();
    const preview = this.reinvestPreview();
    if (!target || !preview || !preview.canReinvest || this.submitting()) return false;
    if (!this.reinvestAmount || Math.abs(preview.amount - this.reinvestAmount) > 0.0005) return false;
    return this.reinvestConfirmName.trim() === target.fullName.trim() && this.reinvestPassword.length > 0;
  }

  async confirmReinvest(): Promise<void> {
    const target = this.reinvestTarget();
    if (!target || !this.reinvestReady() || !this.reinvestAmount) return;

    this.submitting.set(true);
    this.reinvestError.set(null);
    try {
      await firstValueFrom(this.apiClient.post(ApiController.Partners, PartnersOperation.Reinvest, {
        amount: this.reinvestAmount,
        password: this.reinvestPassword,
        notes: this.reinvestNotes.trim() || null,
        clientRequestId: this.reinvestRequestId
      }, { id: target.id }));
      const amount = this.reinvestAmount;
      this.closeReinvest();
      this.successMessage.set(`انعاد استثمار ${amount.toFixed(3)} د.أ من رصيد ${target.fullName} برأس ماله.`);
      await this.reloadAll();
    } catch (err) {
      // كلمة السر ما بتضل بالذاكرة بعد أي محاولة؛ والمفتاح بيضل نفسه (لو الطلب نجح فعلًا وانقطع الرد، إعادة الإرسال ما بتكرر).
      this.reinvestPassword = '';
      this.reinvestError.set(this.errorDetail(err) ?? 'تعذّرت إعادة الاستثمار.');
    } finally {
      this.submitting.set(false);
    }
  }

  // ===== تحقق الشريك بالكاشير (29/9/2026) =====

  /** كرت باركود جديد - بيلغي القديم. التفعيل نفسه من صفحة الإعدادات ("التحقق بباركود الشريك"). */
  async issueBarcode(partner: PartnerDto): Promise<void> {
    const warning = partner.hasCashierBarcode ? '\nالكرت القديم بيبطل يشتغل.' : '';
    if (!confirm(`إصدار باركود شخصي لـ${partner.fullName} (للتحقق وقت السحب من الكاشير)؟${warning}`)) return;
    this.clearMessages();
    try {
      const result = await firstValueFrom(this.apiClient.post<{ barcode: string; issuedAtUtc: string }>(
        ApiController.Partners, PartnersOperation.CashierBarcode, {}, { id: partner.id }));
      const rawSvg = code39Svg(result.barcode, 2, 90);
      this.issuedCard.set({
        partnerName: partner.fullName,
        barcode: result.barcode,
        rawSvg,
        svg: this.sanitizer.bypassSecurityTrustHtml(rawSvg)
      });
      await this.reloadAll();
    } catch (err) {
      this.errorMessage.set(this.errorDetail(err) ?? 'تعذّر إصدار الباركود.');
    }
  }

  async revokeBarcode(partner: PartnerDto): Promise<void> {
    if (!confirm(`إلغاء باركود ${partner.fullName}؟ (كرت ضايع - ما عاد يسحب فيه)`)) return;
    this.clearMessages();
    try {
      await firstValueFrom(this.apiClient.delete(ApiController.Partners, PartnersOperation.CashierBarcode, { id: partner.id }));
      this.successMessage.set('انلغى الباركود.');
      await this.reloadAll();
    } catch (err) {
      this.errorMessage.set(this.errorDetail(err) ?? 'تعذّر إلغاء الباركود.');
    }
  }

  closeIssuedCard(): void {
    this.issuedCard.set(null);
  }

  /** طباعة الكرت بنافذة لحالها (الباركود + الاسم + الأرقام للإدخال اليدوي). */
  printIssuedCard(): void {
    const card = this.issuedCard();
    if (!card) return;
    const win = window.open('', '_blank', 'width=520,height=360');
    if (!win) {
      this.errorMessage.set('المتصفح منع نافذة الطباعة - اسمح بالنوافذ المنبثقة لهالموقع.');
      return;
    }
    const name = card.partnerName.replace(/[<>&]/g, '');
    win.document.write(
      `<!doctype html><html dir="rtl"><head><meta charset="utf-8"><title>كرت ${name}</title>` +
      `<style>body{font-family:sans-serif;text-align:center;margin:24px}.digits{font-family:monospace;font-size:18px;letter-spacing:2px}</style>` +
      `</head><body><h3>${name} - تحقق سحب شريك</h3>${card.rawSvg}<p class="digits">${card.barcode}</p>` +
      `<p style="font-size:12px">احتفظ فيه معك - اللي معه الكرت بيقدر يسحب باسمك من الصندوق.</p></body></html>`);
    win.document.close();
    win.focus();
    win.print();
  }

  // ===== الكشوف =====

  async generateStatement(): Promise<void> {
    const [year, month] = this.statementMonth.split('-').map(Number);
    if (!year || !month) return;
    const exists = this.statements().some(s => s.year === year && s.month === month);
    if (exists && !confirm(`كشف ${month}/${year} موجود - إعادة إصداره بتحسب الربح من جديد وبتستبدل الأنصبة. متأكد؟`)) return;

    this.submitting.set(true);
    this.clearMessages();
    try {
      const statement = await firstValueFrom(
        this.apiClient.post<PartnerStatementDto>(ApiController.Partners, PartnersOperation.GenerateStatement, { branchId: this.branchId, year, month })
      );
      this.selectedStatement.set(statement);
      this.successMessage.set(`نزل كشف ${month}/${year}.`);
      await this.reloadAll();
    } catch (err) {
      this.errorMessage.set(this.errorDetail(err) ?? 'تعذّر إصدار الكشف.');
    } finally {
      this.submitting.set(false);
    }
  }

  async openStatement(summary: PartnerStatementSummaryDto): Promise<void> {
    this.clearMessages();
    try {
      this.selectedStatement.set(await this.statementRequest.run(
        this.apiClient.get<PartnerStatementDto>(ApiController.Partners, PartnersOperation.StatementById, { id: summary.id })
      ));
    } catch (err) {
      if (isRequestCancelled(err)) return;
      this.errorMessage.set(this.errorDetail(err) ?? 'تعذّر جلب الكشف.');
    }
  }

  // ===== السحوبات =====

  async recordWithdrawal(): Promise<void> {
    const partner = this.partners().find(p => p.id === this.withdrawalPartnerId);
    if (!partner || !this.withdrawalAmount || this.withdrawalAmount <= 0) {
      this.errorMessage.set('اختار الشريك واكتب مبلغ أكبر من صفر.');
      return;
    }

    const after = partner.currentBalance - this.withdrawalAmount;
    const source = this.withdrawalSource === 'Drawer' ? 'من الصندوق' : 'من جيبك (بينسجّلك مستحق)';
    const warn = after < 0 ? `\nتنبيه: رصيده بيصير ${after.toFixed(3)} (سلفة على الشهر الجاي).` : '';
    if (!confirm(`${partner.fullName} بيسحب ${this.withdrawalAmount.toFixed(3)} د.أ ${source}؟${warn}`)) return;

    this.submitting.set(true);
    this.clearMessages();
    try {
      await firstValueFrom(this.apiClient.post(ApiController.Partners, PartnersOperation.RecordWithdrawal, {
        partnerId: partner.id,
        amount: this.withdrawalAmount,
        source: this.withdrawalSource,
        notes: this.withdrawalNotes.trim() || null,
        occurredAtUtc: null,
        clientRequestId: this.withdrawalRequestId.for([partner.id, this.withdrawalAmount, this.withdrawalSource])
      }));
      this.withdrawalRequestId.done();
      this.successMessage.set(`انسجّل سحب ${partner.fullName}.`);
      this.withdrawalAmount = null;
      this.withdrawalNotes = '';
      await this.reloadAll();
    } catch (err) {
      this.errorMessage.set(this.errorDetail(err) ?? 'تعذّر تسجيل السحب.');
    } finally {
      this.submitting.set(false);
    }
  }

  /** سحب فوق رصيد الشريك بانتظار مراجعة صاحب المحل - "تمت المراجعة" (حفظ له أثر، فمش latestRequest). */
  async markWithdrawalReviewed(withdrawal: PartnerWithdrawalDto): Promise<void> {
    this.submitting.set(true);
    this.clearMessages();
    try {
      await firstValueFrom(this.apiClient.post(ApiController.Partners, PartnersOperation.MarkWithdrawalReviewed, {}, { id: withdrawal.id }));
      this.successMessage.set(`تمت مراجعة سحب ${withdrawal.partnerName}.`);
      await this.reloadAll();
    } catch (err) {
      this.errorMessage.set(this.errorDetail(err) ?? 'تعذّر تعليم السحب كمراجَع.');
    } finally {
      this.submitting.set(false);
    }
  }

  // ===== المستحق لصاحب المحل =====

  async repay(receivable: OwnerReceivableDto): Promise<void> {
    const key = receivable.ownerUserId;
    const amount = this.repayAmount[key];
    const source = this.repaySource[key] ?? 'Drawer';
    if (!amount || amount <= 0 || amount > receivable.balance) {
      this.errorMessage.set(`المبلغ لازم يكون بين 0 و${receivable.balance.toFixed(3)}.`);
      return;
    }
    if (!confirm(`${receivable.ownerName} بيسترجع ${amount.toFixed(3)} د.أ ${source === 'Drawer' ? 'من الصندوق' : 'برّا الصندوق'}؟`)) return;

    this.submitting.set(true);
    this.clearMessages();
    try {
      await firstValueFrom(this.apiClient.post(ApiController.Partners, PartnersOperation.OwnerRepayment, {
        branchId: receivable.branchId,
        ownerUserId: receivable.ownerUserId,
        amount,
        source,
        notes: null,
        clientRequestId: this.repayRequestId.for([receivable.branchId, key, amount, source])
      }));
      this.repayRequestId.done();
      this.repayAmount[key] = null;
      this.successMessage.set('انسجّل الاسترجاع.');
      await this.reloadAll();
    } catch (err) {
      this.errorMessage.set(this.errorDetail(err) ?? 'تعذّر تسجيل الاسترجاع.');
    } finally {
      this.submitting.set(false);
    }
  }

  // ===== مساعدات =====

  private clearMessages(): void {
    this.errorMessage.set(null);
    this.successMessage.set(null);
  }

  private errorDetail(err: unknown): string | null {
    return err && typeof err === 'object' && 'error' in err
      ? ((err as { error?: { detail?: string } }).error?.detail ?? null)
      : null;
  }
}
