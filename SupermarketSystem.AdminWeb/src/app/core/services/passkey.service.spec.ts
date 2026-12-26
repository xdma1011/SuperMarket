import { TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { ApiClient } from '../api/api-client.service';
import { AuthService } from './auth.service';
import { PasskeyService } from './passkey.service';

describe('PasskeyService', () => {
  let service: PasskeyService;
  let api: jasmine.SpyObj<ApiClient>;
  let auth: jasmine.SpyObj<AuthService>;
  const buffer = (...bytes: number[]) => new Uint8Array(bytes).buffer;

  beforeEach(() => {
    localStorage.removeItem('passkey.credential');
    api = jasmine.createSpyObj('ApiClient', ['get', 'post', 'delete']);
    auth = jasmine.createSpyObj('AuthService', ['startSession']);
    TestBed.configureTestingModule({ providers: [{ provide: ApiClient, useValue: api }, { provide: AuthService, useValue: auth }] });
    service = TestBed.inject(PasskeyService);
  });
  afterEach(() => localStorage.removeItem('passkey.credential'));

  it('الدخول: بيبعت التوقيع base64url وبيفتح الجلسة', async () => {
    localStorage.setItem('passkey.credential', '-_8');
    const session = { accessToken: 'a' };
    api.post.and.returnValues(of({ challenge: '-_8' }), of(session));
    const get = spyOn(navigator.credentials, 'get').and.resolveTo({
      rawId: buffer(0xfb, 0xff),
      response: { clientDataJSON: buffer(1), authenticatorData: buffer(2), signature: buffer(3) }
    } as unknown as Credential);

    expect(await service.login('b1')).toBeTrue();

    const options = get.calls.mostRecent().args[0]!.publicKey!;
    expect(Array.from(options.challenge as Uint8Array)).toEqual([0xfb, 0xff]);
    expect(options.userVerification).toBe('required');
    expect(options.allowCredentials!.length).toBe(1);
    expect(api.post.calls.mostRecent().args.slice(0, 3) as unknown[]).toEqual(['auth/passkeys', 'login', {
      challenge: '-_8', credentialId: '-_8', clientDataJson: 'AQ', authenticatorData: 'Ag', signature: 'Aw', branchId: 'b1'
    }]);
    expect(auth.startSession).toHaveBeenCalledWith(session as never);
  });

  it('سكّر نافذة البصمة: false بلا خطأ وبلا جلسة', async () => {
    api.post.and.returnValue(of({ challenge: 'AQ' }));
    spyOn(navigator.credentials, 'get').and.rejectWith(new DOMException('', 'NotAllowedError'));
    expect(await service.login(null)).toBeFalse();
    expect(auth.startSession).not.toHaveBeenCalled();
  });

  it('التفعيل: بيسجّل المفتاح العام وبيتذكّر الجهاز، والحذف بينساه', async () => {
    api.post.and.returnValues(
      of({ challenge: 'AQ', userHandle: 'Ag', username: 'u', displayName: 'مدير', existingCredentialIds: [] }), of(null));
    spyOn(navigator.credentials, 'create').and.resolveTo({
      rawId: buffer(9),
      response: {
        clientDataJSON: buffer(1), getPublicKey: () => buffer(5), getPublicKeyAlgorithm: () => -7, getAuthenticatorData: () => buffer(2)
      }
    } as unknown as Credential);

    await service.enable('secret');

    expect(api.post.calls.first().args[2]).toEqual({ password: 'secret' });
    expect(api.post.calls.mostRecent().args[2]).toEqual(jasmine.objectContaining({ credentialId: 'CQ', publicKey: 'BQ', algorithm: -7 }));
    expect(service.isEnabledOnThisDevice()).toBeTrue();

    api.delete.and.returnValue(of(undefined) as never);
    await service.remove({ id: '1', credentialId: 'CQ', deviceName: null, createdAtUtc: '', lastUsedAtUtc: null });
    expect(service.isEnabledOnThisDevice()).toBeFalse();
  });
});
