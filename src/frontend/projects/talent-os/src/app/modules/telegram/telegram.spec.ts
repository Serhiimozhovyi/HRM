import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { NotificationsService, TelegramPersonDto } from 'api';
import { of, throwError } from 'rxjs';
import { UiToastService } from 'ui';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { MyTelegram } from './my-telegram';
import { TelegramFeatures } from './telegram-features';
import { TelegramPeople } from './telegram-people';
import { TelegramTest } from './telegram-test';

// Лише вигадані дані.
const code = { code: 'ABCD-2345', expiresAt: '2026-12-22T12:00:00Z', link: 'https://t.me/vygadanyi_bot?start=ABCD2345' };
const status = { enabled: true, connected: false, connectedAt: null, codeExpiresAt: null };
const person = (over: Partial<TelegramPersonDto> = {}): TelegramPersonDto => ({
  personId: 'p1', fullName: 'Вигаданий Працівник', departmentName: 'Відділ', positionName: 'Агроном', hasAccount: false, connected: false, canDisconnect: false, codeExpiresAt: null, ...over,
});
const api = {
  getMyTelegram: vi.fn(), issueMyTelegramCode: vi.fn(), disconnectMyTelegram: vi.fn(), listTelegramPeople: vi.fn(), issueTelegramCode: vi.fn(), disconnectTelegramPerson: vi.fn(),
  listTelegramTestMessages: vi.fn(), sendTelegramTestMessage: vi.fn(),
};
const toast = { success: vi.fn(), error: vi.fn() };
const $ = (test: string) => document.body.querySelector<HTMLElement>(`[data-test="${test}"]`);
const off = () => throwError(() => new HttpErrorResponse({ status: 404, error: { code: 'feature_disabled' } }));

beforeEach(() => {
  document.body.replaceChildren();
  for (const f of [...Object.values(api), toast.success, toast.error]) f.mockReset();
  api.getMyTelegram.mockReturnValue(of(status));
  api.issueMyTelegramCode.mockReturnValue(of(code));
  api.issueTelegramCode.mockReturnValue(of(code));
  api.disconnectMyTelegram.mockReturnValue(of(undefined));
  api.listTelegramPeople.mockReturnValue(of([person()]));
  api.listTelegramTestMessages.mockReturnValue(of([]));
  TestBed.configureTestingModule({
    providers: [provideTestI18n(), provideRouter([]), provideFakeAuth(['notifications.telegram.manage', 'notifications.telegram.test']),
      { provide: NotificationsService, useValue: api }, { provide: UiToastService, useValue: toast }],
  });
});

async function open<T>(type: new () => T) {
  const f = TestBed.createComponent(type);
  document.body.appendChild(f.nativeElement as HTMLElement);
  await f.whenStable();
  const click = async (test: string) => { $(test)!.click(); await f.whenStable(); };
  return { f, click };
}

describe('Нагадування в Telegram (ADR-0040)', () => {
  it('код — лише після згоди; після підключення код зникає, відключити можна', async () => {
    const { click } = await open(MyTelegram);
    expect(($('tg-issue') as HTMLButtonElement).disabled).toBe(true);
    await click('tg-consent');
    await click('tg-issue');
    expect(api.issueMyTelegramCode).toHaveBeenCalledWith({ body: { consent: true } });
    expect($('tg-code')!.textContent).toContain('ABCD-2345');
    expect($('tg-open')!.getAttribute('href')).toBe(code.link);
    await click('tg-check');
    expect(toast.error).toHaveBeenCalledOnce();
    api.getMyTelegram.mockReturnValue(of({ ...status, connected: true, connectedAt: '2026-12-22T10:00:00Z' }));
    await click('tg-check');
    expect($('tg-code')).toBeNull();
    api.getMyTelegram.mockReturnValue(of(status));
    await click('tg-disconnect');
    expect(api.disconnectMyTelegram).toHaveBeenCalledOnce();
    expect($('tg-connected')).toBeNull();
  });

  it('канал вимкнено: підключити не можна, але підключений чат можна відключити', async () => {
    api.getMyTelegram.mockReturnValue(of({ ...status, enabled: false }));
    await open(MyTelegram);
    expect($('tg-off')).not.toBeNull();
    expect($('tg-issue')).toBeNull();
    document.body.replaceChildren();
    api.getMyTelegram.mockReturnValue(of({ ...status, enabled: false, connected: true, connectedAt: '2026-12-22T10:00:00Z' }));
    await open(MyTelegram);
    expect($('tg-disconnect')).not.toBeNull();
  });

  it('папірець: код за згодою людини, без ПІБ на аркуші', async () => {
    const { click } = await open(TelegramPeople);
    await click('tgp-issue');
    expect(($('tgp-confirm') as HTMLButtonElement).disabled).toBe(true);
    await click('tgp-consent');
    await click('tgp-confirm');
    expect(api.issueTelegramCode).toHaveBeenCalledWith({ personId: 'p1', body: { consent: true } }, expect.anything());
    const slip = $('slip')!.textContent;
    expect(slip).toContain('ABCD-2345');
    expect(slip).toContain('@vygadanyi_bot');
    expect(slip).toContain('/stop');
    expect(slip).not.toContain('Вигаданий');
    await click('slip-back');
    expect($('slip')).toBeNull();
    expect(document.body.textContent).not.toContain('ABCD-2345');
  });

  it('людина з обліковим записом підключає себе сама; вимкнену функцію сторінка пояснює', async () => {
    api.listTelegramPeople.mockReturnValue(of([person({ hasAccount: true, connected: true })]));
    await open(TelegramPeople);
    expect($('tgp-issue')).toBeNull();
    expect($('tgp-disconnect')).toBeNull();
    document.body.replaceChildren();
    api.listTelegramPeople.mockReturnValue(off());
    await open(TelegramPeople);
    expect($('tgp-off')).not.toBeNull();
  });

  it('тестова сторінка надсилає боту повідомлення й показує відповідь', async () => {
    api.sendTelegramTestMessage.mockReturnValue(of([{ id: 2, inbound: false, chatId: 'chat-1', text: 'Готово', at: '2026-12-22T10:00:00Z' }]));
    const { f, click } = await open(TelegramTest);
    const input = $('tgt-text') as HTMLInputElement;
    input.value = 'ABCD-2345';
    input.dispatchEvent(new Event('input'));
    await f.whenStable();
    await click('tgt-send');
    expect(api.sendTelegramTestMessage).toHaveBeenCalledWith({ body: { chatId: 'chat-1', text: 'ABCD-2345' } });
    expect($('tgt-message')!.textContent).toContain('Готово');
  });

  it('меню: тестова сторінка лише із заглушкою, без каналу пунктів немає', async () => {
    const features = TestBed.inject(TelegramFeatures);
    api.listTelegramTestMessages.mockReturnValue(off());
    await features.load();
    expect([features.on(), features.mine(), features.test()]).toEqual([true, true, false]);
    TestBed.resetTestingModule();
    api.getMyTelegram.mockReturnValue(of({ ...status, enabled: false }));
    TestBed.configureTestingModule({ providers: [provideFakeAuth(['notifications.telegram.test']), { provide: NotificationsService, useValue: api }] });
    const none = TestBed.inject(TelegramFeatures);
    await none.load();
    expect([none.on(), none.mine(), none.test()]).toEqual([false, false, false]);
  });
});
