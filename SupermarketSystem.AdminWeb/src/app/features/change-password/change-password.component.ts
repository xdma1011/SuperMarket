import { DatePipe } from '@angular/common';
import { Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { ApiClient } from '../../core/api/api-client.service';
import { ApiController } from '../../core/api/api-controller.enum';
import { AuthOperation } from '../../core/api/operations';
import { InstallService } from '../../core/services/install.service';
import { PasskeyDto, PasskeyService } from '../../core/services/passkey.service';

const MIN_PASSWORD_LENGTH = 6;

/** المستخدم بيغيّر كلمة سره هو - السيرفر بيلغي باقي جلسات الحساب وبيخلي هالجلسة. */
@Component({
  selector: 'app-change-password',
  standalone: true,
  imports: [FormsModule, DatePipe],
  templateUrl: './change-password.component.html',
  styleUrl: './change-password.component.css'
})
export class ChangePasswordComponent implements OnInit {
  private readonly apiClient = inject(ApiClient);

  private readonly passkeys = inject(PasskeyService);
  readonly installer = inject(InstallService);

  readonly passkeyAvailable = signal<boolean | null>(null);
  readonly passkeyEnabledHere = signal(false);
  readonly devices = signal<PasskeyDto[]>([]);
  readonly passkeyBusy = signal(false);
  readonly passkeyMessage = signal<{ text: string; ok: boolean } | null>(null);
  passkeyPassword = '';

  currentPassword = '';
  newPassword = '';
  confirmPassword = '';

  readonly submitting = signal(false);
  readonly errorMessage = signal<string | null>(null);
  readonly successMessage = signal<string | null>(null);

  async ngOnInit(): Promise<void> {
    this.passkeyAvailable.set(await this.passkeys.isAvailable());
    await this.loadDevices();
  }

  private async loadDevices(): Promise<void> {
    try {
      const devices = await this.passkeys.list();
      this.devices.set(Array.isArray(devices) ? devices : []);
      // انمسحت من السيرفر (تغيّرت كلمة السر مثلًا): الزر بصفحة الدخول ما لازم يضل.
      if (!this.devices().some(d => d.credentialId === this.passkeys.deviceCredential())) this.passkeys.forgetThisDevice();
      this.passkeyEnabledHere.set(this.passkeys.isEnabledOnThisDevice());
    } catch {
      /* القائمة بس - باقي الصفحة شغّال. */
    }
  }

  async enablePasskey(): Promise<void> {
    if (!this.passkeyPassword) {
      this.passkeyMessage.set({ text: 'اكتب كلمة السر الحالية أول.', ok: false });
      return;
    }
    this.passkeyBusy.set(true);
    this.passkeyMessage.set(null);
    try {
      await this.passkeys.enable(this.passkeyPassword);
      this.passkeyPassword = '';
      this.passkeyMessage.set({ text: '✓ تفعّلت. المرة الجاية بتدخل ببصمتك من هالجهاز.', ok: true });
      await this.loadDevices();
    } catch (err) {
      const cancelled = err instanceof DOMException && err.name === 'NotAllowedError';
      const already = err instanceof DOMException && err.name === 'InvalidStateError';
      this.passkeyMessage.set({
        text: cancelled ? 'انلغى التفعيل قبل ما يخلص.' : already ? 'هالجهاز مفعّل من قبل.' : this.detail(err) ?? 'ما زبط تفعيل البصمة على هالجهاز.',
        ok: false
      });
    } finally {
      this.passkeyBusy.set(false);
    }
  }

  async removeDevice(device: PasskeyDto): Promise<void> {
    if (!confirm(`إيقاف الدخول بالبصمة من "${device.deviceName ?? 'جهاز'}"؟`)) return;
    this.passkeyBusy.set(true);
    try {
      await this.passkeys.remove(device);
      this.passkeyMessage.set({ text: 'انوقفت البصمة لهالجهاز.', ok: true });
      await this.loadDevices();
    } catch (err) {
      this.passkeyMessage.set({ text: this.detail(err) ?? 'تعذّر الإيقاف.', ok: false });
    } finally {
      this.passkeyBusy.set(false);
    }
  }

  private detail(err: unknown): string | null {
    return err && typeof err === 'object' && 'error' in err ? (err as { error?: { detail?: string } }).error?.detail ?? null : null;
  }

  async submit(): Promise<void> {
    this.errorMessage.set(null);
    this.successMessage.set(null);
    if (!this.currentPassword || this.newPassword.length < MIN_PASSWORD_LENGTH) {
      this.errorMessage.set(`اكتب كلمة السر الحالية، والجديدة ${MIN_PASSWORD_LENGTH} خانات أو أكتر.`);
      return;
    }
    if (this.newPassword !== this.confirmPassword) {
      this.errorMessage.set('تأكيد كلمة السر مش مطابق.');
      return;
    }

    this.submitting.set(true);
    try {
      await firstValueFrom(this.apiClient.post(ApiController.Auth, AuthOperation.ChangePassword, {
        currentPassword: this.currentPassword,
        newPassword: this.newPassword
      }));
      this.currentPassword = this.newPassword = this.confirmPassword = '';
      this.successMessage.set('✓ تغيّرت كلمة السر. باقي الأجهزة الداخلة بحسابك طلعت، والبصمة انوقفت - فعّلها من جديد إذا بدك.');
      await this.loadDevices();
    } catch (err) {
      this.errorMessage.set(this.detail(err) ?? 'تعذّر تغيير كلمة السر.');
    } finally {
      this.submitting.set(false);
    }
  }
}
