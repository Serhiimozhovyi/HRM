import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { MyGroupDto, PsychologyService } from 'api';
import { UiToastService } from 'ui';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { CareGroups } from './care-groups';

const base: MyGroupDto = {
  id: 'g1', kind: 'support_group', title: 'Тестова група', startsAt: '2026-12-20T08:00:00Z', endsAt: '2026-12-20T09:00:00Z', format: 'online',
  location: null, capacity: 10, freeSeats: 4, registrationClosesAt: null, status: 'announced', myStatus: null, description: null, meetingLink: null,
  canRegister: true, canCancel: false,
};
const groups: MyGroupDto[] = [
  base,
  { ...base, id: 'g2', title: 'Тестовий тренінг', kind: 'training', myStatus: 'registered', description: 'Тестовий опис', meetingLink: 'https://meet.example.test/g',
    canRegister: false, canCancel: true },
  { ...base, id: 'g3', title: 'Тестова лекція', kind: 'lecture', myStatus: 'registered', canRegister: false, canCancel: false },
];

describe('CareGroups', () => {
  const api = {
    listMyPsychGroups: vi.fn((): unknown => of(groups)),
    getPsychConsent: vi.fn(() => of({ version: 3, text: 'Тестовий текст згоди' })),
    registerMyPsychGroup: vi.fn(() => of({})),
    cancelMyPsychGroup: vi.fn(() => of(undefined)),
    acceptMyPsychGroupOffer: vi.fn(() => of({})),
  };

  async function setup(list?: () => unknown) {
    Object.values(api).forEach((f) => f.mockClear());
    api.listMyPsychGroups.mockImplementation(list ?? (() => of(groups)));
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), provideFakeAuth(['psych.booking.self']), provideRouter([]),
        { provide: UiToastService, useValue: { success: vi.fn() } }, { provide: PsychologyService, useValue: api }],
    });
    const fixture = TestBed.createComponent(CareGroups);
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    const click = async (target: Element | null) => { (target as HTMLElement).click(); fixture.detectChanges(); await fixture.whenStable(); };
    return { fixture, el, click };
  }

  it('анонс — вільні місця й «Зареєструватися»; зареєстрованому — опис, посилання й скасування', async () => {
    const { el } = await setup();
    const rows = el.querySelectorAll('[data-test="group"]');
    expect(rows.length).toBe(3);
    expect(rows[0].querySelector('[data-test="register"]')).not.toBeNull();
    expect(rows[0].querySelector('[data-test="seats"]')?.textContent).toContain('4');
    expect(rows[0].querySelector('[data-test="description"]')).toBeNull();
    expect(rows[0].querySelector('[data-test="ics"]')).toBeNull();
    expect(rows[1].querySelector('[data-test="ics"]')).not.toBeNull();
    expect(rows[1].querySelector('[data-test="description"]')?.textContent).toContain('Тестовий опис');
    expect(rows[1].querySelector('[data-test="meeting-link"]')?.getAttribute('href')).toBe('https://meet.example.test/g');
    expect(rows[1].querySelector('[data-test="cancel"]')).not.toBeNull();
    expect(rows[2].querySelector('[data-test="cancel"]')).toBeNull();
    expect(rows[2].querySelector('[data-test="too-late"]')).not.toBeNull();
  });

  it('реєстрація лише після згоди актуальної версії', async () => {
    const { el, click, fixture } = await setup();
    await click(el.querySelector('[data-test="register"]'));
    const confirm = el.querySelector('[data-test="register-confirm"]') as HTMLButtonElement;
    expect(el.querySelector('[data-test="consent-text"]')?.textContent).toContain('Тестовий текст згоди');
    expect(confirm.disabled).toBe(true);
    const box = el.querySelector('[data-test="consent-check"]') as HTMLInputElement;
    box.checked = true; box.dispatchEvent(new Event('change')); fixture.detectChanges();
    await click(el.querySelector('[data-test="register-confirm"]'));
    expect(api.registerMyPsychGroup).toHaveBeenCalledWith({ id: 'g1', body: { consentVersion: 3 } });
  });

  it('скасування — через підтвердження', async () => {
    const { el, click } = await setup();
    await click(el.querySelectorAll('[data-test="group"]')[1].querySelector('[data-test="cancel"]'));
    await click(el.querySelector('[data-test="cancel-confirm"]'));
    expect(api.cancelMyPsychGroup).toHaveBeenCalledWith({ id: 'g2' });
  });

  it('повний захід — «До листа очікування»; у черзі — позиція й вихід; пропозиція — «Прийняти місце» зі строком', async () => {
    const { el, click } = await setup(() => of([
      { ...base, id: 'f1', freeSeats: 0 },
      { ...base, id: 'w1', freeSeats: 0, myStatus: 'waitlisted', waitlistPosition: 2, canRegister: false, canCancel: true },
      { ...base, id: 'o1', freeSeats: 0, myStatus: 'offered', offerExpiresAt: '2026-12-19T08:00:00Z', canAcceptOffer: true, canRegister: false, canCancel: true },
    ]));
    const rows = el.querySelectorAll('[data-test="group"]');
    expect(rows[0].querySelector('[data-test="register"]')?.textContent).toContain('До листа очікування');
    expect(rows[1].querySelector('[data-test="position"]')?.textContent).toContain('2');
    expect(rows[1].querySelector('[data-test="cancel"]')?.textContent).toContain('Вийти з черги');
    expect(rows[2].querySelector('[data-test="offer-until"]')?.textContent).toContain('19.12.2026');
    expect(rows[2].querySelector('[data-test="cancel"]')?.textContent).toContain('Відмовитися');
    await click(rows[2].querySelector('[data-test="accept-offer"]'));
    expect(api.acceptMyPsychGroupOffer).toHaveBeenCalledWith({ id: 'o1' });
  });

  it('вимкнений тогл (404) — повідомлення замість списку', async () => {
    const { el } = await setup(() => throwError(() => new HttpErrorResponse({ status: 404 })));
    expect(el.querySelector('[data-test="groups-off"]')).not.toBeNull();
  });
});
