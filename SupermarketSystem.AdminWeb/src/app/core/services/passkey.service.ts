import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { ApiClient } from '../api/api-client.service';
import { ApiController } from '../api/api-controller.enum';
import { PasskeysOperation } from '../api/operations';
import { AuthService, LoginResponse } from './auth.service';

export interface PasskeyDto {
  id: string;
  credentialId: string;
  deviceName: string | null;
  createdAtUtc: string;
  lastUsedAtUtc: string | null;
}

interface RegistrationOptions {
  challenge: string;
  userHandle: string;
  username: string;
  displayName: string;
  existingCredentialIds: string[];
}

/** معرّف البصمة المفعّلة على هالجهاز (مش سر) - صفحة الدخول بتعرض الزر على أساسه. */
const DEVICE_CREDENTIAL_KEY = 'passkey.credential';
const TIMEOUT_MS = 60_000;

function toBase64Url(value: ArrayBuffer): string {
  let text = '';
  new Uint8Array(value).forEach(byte => (text += String.fromCharCode(byte)));
  return btoa(text).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
}

function fromBase64Url(value: string): Uint8Array {
  const text = atob(value.replace(/-/g, '+').replace(/_/g, '/'));
  return Uint8Array.from(text, char => char.charCodeAt(0));
}

/** الدخول بالبصمة/الوجه (WebAuthn). البصمة بتضل بالجهاز - السيرفر عنده مفتاح عام بس. */
@Injectable({ providedIn: 'root' })
export class PasskeyService {
  private readonly apiClient = inject(ApiClient);
  private readonly auth = inject(AuthService);

  /** الجهاز فيه قارئ بصمة/وجه، والموقع https (المتصفح بيخفيها غير هيك). */
  async isAvailable(): Promise<boolean> {
    try {
      return window.isSecureContext && 'PublicKeyCredential' in window
        && (await PublicKeyCredential.isUserVerifyingPlatformAuthenticatorAvailable());
    } catch {
      return false;
    }
  }

  isEnabledOnThisDevice(): boolean {
    return this.deviceCredential() !== null;
  }

  deviceCredential(): string | null {
    try {
      return localStorage.getItem(DEVICE_CREDENTIAL_KEY);
    } catch {
      return null;
    }
  }

  forgetThisDevice(): void {
    try {
      localStorage.removeItem(DEVICE_CREDENTIAL_KEY);
    } catch {
      /* التخزين ممنوع. */
    }
  }

  list(): Promise<PasskeyDto[]> {
    return firstValueFrom(this.apiClient.get<PasskeyDto[]>(ApiController.Passkeys, PasskeysOperation.List));
  }

  async remove(passkey: PasskeyDto): Promise<void> {
    await firstValueFrom(this.apiClient.delete(ApiController.Passkeys, PasskeysOperation.Delete, { id: passkey.id }));
    if (passkey.credentialId === this.deviceCredential()) this.forgetThisDevice();
  }

  async enable(password: string): Promise<void> {
    const options = await firstValueFrom(
      this.apiClient.post<RegistrationOptions>(ApiController.Passkeys, PasskeysOperation.RegisterOptions, { password })
    );
    const credential = (await navigator.credentials.create({
      publicKey: {
        challenge: fromBase64Url(options.challenge),
        rp: { name: 'لوحة إدارة المحل', id: location.hostname },
        user: { id: fromBase64Url(options.userHandle), name: options.username, displayName: options.displayName },
        pubKeyCredParams: [{ type: 'public-key', alg: -7 }, { type: 'public-key', alg: -257 }],
        authenticatorSelection: { authenticatorAttachment: 'platform', residentKey: 'required', userVerification: 'required' },
        excludeCredentials: options.existingCredentialIds.map(id => ({ type: 'public-key' as const, id: fromBase64Url(id) })),
        attestation: 'none',
        timeout: TIMEOUT_MS
      }
    })) as PublicKeyCredential | null;
    if (!credential) throw new Error('no credential');

    const response = credential.response as AuthenticatorAttestationResponse;
    const publicKey = response.getPublicKey();
    if (!publicKey) throw new Error('unsupported key');
    const credentialId = toBase64Url(credential.rawId);
    await firstValueFrom(this.apiClient.post(ApiController.Passkeys, PasskeysOperation.Register, {
      challenge: options.challenge,
      credentialId,
      publicKey: toBase64Url(publicKey),
      algorithm: response.getPublicKeyAlgorithm(),
      clientDataJson: toBase64Url(response.clientDataJSON),
      authenticatorData: toBase64Url(response.getAuthenticatorData()),
      deviceName: this.deviceName()
    }));
    try {
      localStorage.setItem(DEVICE_CREDENTIAL_KEY, credentialId);
    } catch {
      /* التخزين ممنوع - الدخول بكلمة السر بيضل شغّال. */
    }
  }

  /** @returns false لو المستخدم سكّر نافذة البصمة. باقي الأخطاء بتنرمى للصفحة. */
  async login(branchId: string | null): Promise<boolean> {
    const known = this.deviceCredential();
    const { challenge } = await firstValueFrom(
      this.apiClient.post<{ challenge: string }>(ApiController.Passkeys, PasskeysOperation.LoginOptions)
    );
    let credential: PublicKeyCredential | null;
    try {
      credential = (await navigator.credentials.get({
        publicKey: {
          challenge: fromBase64Url(challenge),
          rpId: location.hostname,
          userVerification: 'required',
          allowCredentials: known ? [{ type: 'public-key', id: fromBase64Url(known), transports: ['internal'] }] : [],
          timeout: TIMEOUT_MS
        }
      })) as PublicKeyCredential | null;
    } catch (err) {
      if (err instanceof DOMException && (err.name === 'NotAllowedError' || err.name === 'AbortError')) return false;
      throw err;
    }
    if (!credential) return false;

    const response = credential.response as AuthenticatorAssertionResponse;
    const session = await firstValueFrom(this.apiClient.post<LoginResponse>(ApiController.Passkeys, PasskeysOperation.Login, {
      challenge,
      credentialId: toBase64Url(credential.rawId),
      clientDataJson: toBase64Url(response.clientDataJSON),
      authenticatorData: toBase64Url(response.authenticatorData),
      signature: toBase64Url(response.signature),
      branchId
    }));
    this.auth.startSession(session);
    return true;
  }

  private deviceName(): string {
    const agent = navigator.userAgent;
    const device = /iPhone/.test(agent) ? 'iPhone' : /iPad/.test(agent) ? 'iPad' : /Android/.test(agent) ? 'تلفون أندرويد'
      : /Windows/.test(agent) ? 'كمبيوتر ويندوز' : /Mac/.test(agent) ? 'Mac' : 'جهاز';
    const browser = /Edg\//.test(agent) ? 'Edge' : /SamsungBrowser/.test(agent) ? 'Samsung' : /Chrome\//.test(agent) ? 'Chrome'
      : /Firefox\//.test(agent) ? 'Firefox' : /Safari\//.test(agent) ? 'Safari' : '';
    return browser ? `${device} - ${browser}` : device;
  }
}
