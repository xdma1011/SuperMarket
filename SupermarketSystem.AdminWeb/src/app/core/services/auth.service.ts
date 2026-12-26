import { Injectable, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { ApiClient } from '../api/api-client.service';
import { ApiController } from '../api/api-controller.enum';
import { AuthOperation } from '../api/operations';

export type ClientAppType = 'Cashier' | 'Admin';

export interface LoginRequest {
  username: string;
  password: string;
  appType: ClientAppType;
  branchId: string | null;
}

export interface LoginResponse {
  accessToken: string;
  accessTokenExpiresAtUtc: string;
  refreshToken: string;
  refreshTokenExpiresAtUtc: string;
  userId: string;
  fullName: string;
  branchId: string | null;
  previousSessionRevoked: boolean;
}

export interface RefreshTokenResponse {
  accessToken: string;
  accessTokenExpiresAtUtc: string;
  refreshToken: string;
  refreshTokenExpiresAtUtc: string;
}

export interface PublicBranchDto {
  id: string;
  name: string;
}

/**
 * التوكن الحي (accessToken) يُحفظ بالذاكرة فقط (signal)، لا بـlocalStorage
 * ولا sessionStorage — لو تسرّبت الصفحة لـXSS، ما في توكن جاهز يُقرأ من
 * التخزين. refreshToken وحده يُحفظ بـsessionStorage (يُمحى تلقائيًا لما
 * التبويب يُقفل).
 *
 * استمرارية الجلسة عند F5: الذاكرة (وبالتالي accessToken) تُمحى تلقائيًا
 * عند أي تحديث للصفحة — هذا طبيعي بـJavaScript. الحل: عند إقلاع التطبيق
 * (main.ts، عبر APP_INITIALIZER)، نحاول تجديد صامت باستخدام refreshToken
 * المخزَّن بـsessionStorage *قبل* ما الموجّه (Router) يقرر أي صفحة يفتح.
 * لو نجح التجديد، المستخدم يضل داخل التطبيق بلا ما يحس بأي انقطاع.
 */
@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly refreshTokenStorageKey = 'refresh_token';

  readonly accessToken = signal<string | null>(null);
  readonly currentUserFullName = signal<string | null>(null);
  readonly isAuthenticated = signal<boolean>(false);

  /** فرع جلسة المستخدم (claim branch_id بالتوكن) - الافتراضي بكل صفحة فيها اختيار فرع. */
  readonly currentBranchId = signal<string | null>(null);

  /**
   * الفرع الافتراضي لقائمة فروع: فرع المستخدم لو موجود فيها، وإلا أول فرع. كانت كل صفحة
   * تختار أول فرع بالقائمة - صاحب محل بفرعين كان يشوف تقارير الفرع التاني أو صفحة فاضية.
   */
  defaultBranchId(branches: { id: string }[]): string {
    const find = (id: string | null) => branches.find(b => b.id.toLowerCase() === id?.toLowerCase())?.id;
    // "?branch=" من البحث العام: موظف/شريك بفرع تاني - الصفحة لازم تفتح على فرعه.
    return find(new URLSearchParams(location.search).get('branch')) ?? find(this.currentBranchId()) ?? branches[0]?.id ?? '';
  }

  constructor(private readonly apiClient: ApiClient) {}

  async getPublicBranches(): Promise<PublicBranchDto[]> {
    return firstValueFrom(
      this.apiClient.get<PublicBranchDto[]>(ApiController.Auth, AuthOperation.PublicBranches)
    );
  }

  async login(
    username: string,
    password: string,
    branchId: string | null
  ): Promise<{ success: true } | { success: false; message: string }> {
    const body: LoginRequest = { username, password, appType: 'Admin', branchId };

    try {
      const response = await firstValueFrom(
        this.apiClient.post<LoginResponse>(ApiController.Auth, AuthOperation.Login, body)
      );

      this.startSession(response);

      return { success: true };
    } catch (err: unknown) {
      // نعرض رسالة الباك إند الفعلية (err.error.detail) لو موجودة - نفس
      // نمط باقي الصفحات بالتطبيق. الباك إند بالفعل بيرجّع رسائل مختلفة
      // ومقصودة لأسباب مختلفة (قفل مؤقت بمدة محدَّدة، فرع غير مصرَّح) -
      // مبدأ "رسالة واحدة" عنده مقصور فقط على حالة اسم المستخدم/كلمة السر
      // غلط (لمنع تخمين أسماء المستخدمين)، مش كل سبب فشل ممكن. بلع الرسالة
      // هون كان يخفي حتى أعطال سيرفر حقيقية (500) خلف "كلمة سر غلط" مضلِّلة.
      const detail =
        err && typeof err === 'object' && 'error' in err
          ? (err as { error?: { detail?: string } }).error?.detail
          : null;
      return { success: false, message: detail ?? 'اسم المستخدم أو كلمة السر غير صحيحة.' };
    }
  }

  /** جلسة جديدة من السيرفر - كلمة سر أو بصمة. */
  startSession(response: LoginResponse): void {
    this.applySession(response.accessToken, response.refreshToken, response.fullName);
  }

  /**
   * مسح محلي فوري بلا أي استدعاء شبكة — يُستخدم لما الباك إند نفسه رجّع
   * 401 (يعني الجلسة أصلًا مش صالحة عنده، استدعاء /auth/logout كان رح
   * يفشل بنفس السبب). بخلاف logout() العادية، ما فيها async ولا محاولة
   * إبطال بالسيرفر — الجلسة أصلًا مُبطَلة هناك.
   */
  forceLogoutLocally(): void {
    this.clearSession();
  }

  async logout(): Promise<void> {
    const refreshToken = sessionStorage.getItem(this.refreshTokenStorageKey);

    this.clearSession();

    if (refreshToken) {
      try {
        await firstValueFrom(this.apiClient.post(ApiController.Auth, AuthOperation.Logout, { refreshToken }));
      } catch {
        /* متعمَّد: فشل استدعاء الخروج بالسيرفر لا يوقف الخروج بالواجهة. */
      }
    }
  }

  /**
   * يُستدعى مرة وحدة عند إقلاع التطبيق (APP_INITIALIZER) — قبل ما
   * الموجّه يقرر أي مسار يفعّل. لو ما في refreshToken محفوظ، أو فشل
   * التجديد (منتهي، مُبطَل، إلخ)، الجلسة تبقى فاضية بهدوء — المستخدم
   * ببساطة يوصله authGuard لصفحة الدخول، بلا أي رسالة خطأ مزعجة.
   */
  async restoreSession(): Promise<void> {
    const refreshToken = sessionStorage.getItem(this.refreshTokenStorageKey);
    if (!refreshToken) {
      return;
    }

    try {
      const response = await firstValueFrom(
        this.apiClient.post<RefreshTokenResponse>(ApiController.Auth, AuthOperation.Refresh, { refreshToken })
      );

      const username = this.extractUsernameFromToken(response.accessToken);
      this.applySession(response.accessToken, response.refreshToken, username ?? '');
    } catch {
      this.clearSession();
    }
  }

  /**
   * التوكن عمره 15 دقيقة - بلا هالتجديد كان المدير يطلع لصفحة الدخول بنص شغله. طلب واحد للكل: توكن التجديد بيتغيّر كل مرة،
   * وطلبين سوا كانوا يلغوا بعض. false = الجلسة فعلًا خلصت أو انوقفت.
   */
  refreshSession(): Promise<boolean> {
    this.refreshing ??= this.tryRefresh().finally(() => (this.refreshing = null));
    return this.refreshing;
  }

  private refreshing: Promise<boolean> | null = null;

  private async tryRefresh(): Promise<boolean> {
    const refreshToken = sessionStorage.getItem(this.refreshTokenStorageKey);
    if (!refreshToken) return false;
    try {
      const response = await firstValueFrom(
        this.apiClient.post<RefreshTokenResponse>(ApiController.Auth, AuthOperation.Refresh, { refreshToken })
      );
      this.applySession(response.accessToken, response.refreshToken, this.currentUserFullName() ?? '');
      return true;
    } catch {
      return false;
    }
  }

  private applySession(accessToken: string, refreshToken: string, fullNameOrUsername: string): void {
    this.accessToken.set(accessToken);
    this.currentUserFullName.set(fullNameOrUsername);
    this.isAuthenticated.set(true);
    this.currentBranchId.set(this.readTokenClaim(accessToken, 'branch_id'));
    sessionStorage.setItem(this.refreshTokenStorageKey, refreshToken);
  }

  private clearSession(): void {
    this.accessToken.set(null);
    this.currentUserFullName.set(null);
    this.isAuthenticated.set(false);
    this.currentBranchId.set(null);
    sessionStorage.removeItem(this.refreshTokenStorageKey);
  }

  /**
   * فك ترميز جزء الـpayload من الـJWT محليًا (بلا أي استدعاء شبكة) لقراءة
   * اسم المستخدم (unique_name) — endpoint التجديد لا يرجّع الاسم الكامل
   * أصلًا (تصميم الباك إند: التجديد يرجّع توكنات فقط)، والتوكن نفسه أصلًا
   * حامل الاسم بداخله. هذا عرض واجهة بحت، لا قرار أمني — القيمة المعروضة
   * لا تُستخدم لأي فحص صلاحية، فك الترميز بلا تحقق من التوقيع كافٍ تمامًا
   * هون (التحقق الفعلي من صحة التوكن دائمًا مسؤولية الباك إند).
   */
  private extractUsernameFromToken(token: string): string | null {
    return this.readTokenClaim(token, 'unique_name');
  }

  private readTokenClaim(token: string, claim: string): string | null {
    try {
      const payloadBase64 = token.split('.')[1];
      const payloadJson = atob(payloadBase64.replace(/-/g, '+').replace(/_/g, '/'));
      const payload = JSON.parse(payloadJson) as Record<string, unknown>;
      return (payload[claim] as string) ?? null;
    } catch {
      return null;
    }
  }
}
