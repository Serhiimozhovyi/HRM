import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { PsychologyService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { PsychStats } from './psych-stats';

const stats = {
  period: 'quarter', from: '2026-10-01', to: '2026-12-31', minGroup: 5,
  enterprises: [
    { enterpriseId: 'e1', enterprise: 'Тест-підприємство А', suppressed: false, display: null, consultations: 12, uniqueClients: 8, repeat: { value: 4, suppressed: false },
      byFormat: { online: { value: 7, suppressed: false }, in_person: { value: null, suppressed: true }, phone: { value: 5, suppressed: false } },
      byCategory: { employee: { value: 8, suppressed: false }, veteran: { value: null, suppressed: true } },
      topics: [{ code: 't1', title: 'Тестова тематика', share: 0.5 }] },
    { enterpriseId: 'e2', enterprise: 'Тест-підприємство Б', suppressed: true, display: '< 5', consultations: null, uniqueClients: null, repeat: null, byFormat: null, byCategory: null, topics: null },
  ],
};

describe('PsychStats', () => {
  async function setup(result: unknown) {
    const get = vi.fn(() => result);
    TestBed.configureTestingModule({ providers: [provideTestI18n(), provideRouter([]), provideFakeAuth(['psych.stats.read']), { provide: PsychologyService, useValue: { getPsychStats: get } }] });
    const fixture = TestBed.createComponent(PsychStats);
    await fixture.whenStable();
    return { get, fixture, el: fixture.nativeElement as HTMLElement };
  }

  it('агрегати за підприємствами; малі групи — «< 5» без чисел, імен немає', async () => {
    const { el, get } = await setup(of(stats));
    expect(get).toHaveBeenCalledWith({ period: 'quarter' });
    const cards = el.querySelectorAll('[data-test="enterprise"]');
    expect(cards.length).toBe(2);
    expect(cards[0].querySelector('[data-test="stat-clients"]')?.textContent?.trim()).toBe('8');
    expect(cards[0].textContent).toContain('< 5'); // придушені клітинки формату й категорії
    expect(cards[0].textContent).toContain('50%');
    expect(cards[1].querySelector('[data-test="suppressed"]')?.textContent).toContain('< 5');
    expect(cards[1].querySelector('[data-test="stat-clients"]')).toBeNull();
  });

  it('вимкнений тогл (404) — повідомлення замість даних', async () => {
    const { el } = await setup(throwError(() => new HttpErrorResponse({ status: 404 })));
    expect(el.querySelector('[data-test="stats-off"]')).not.toBeNull();
  });

  it('F-106/3: зміна періоду — нова серверна вибірка; прихована клітинка — нейтральна заглушка, підсумок лише серверний', async () => {
    const month = { ...stats, period: 'month', enterprises: [{ ...stats.enterprises[0], consultations: 6, uniqueClients: 6,
      byFormat: { online: { value: null, suppressed: true }, in_person: { value: null, suppressed: true }, phone: { value: 6, suppressed: false } } }] };
    const { el, get, fixture } = await setup(of(stats));
    get.mockReturnValue(of(month));
    const sel = el.querySelector('[data-test="stats-period"]') as HTMLSelectElement;
    sel.value = 'month';
    sel.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    expect(get).toHaveBeenLastCalledWith({ period: 'month' });
    const card = el.querySelector('[data-test="enterprise"]')!;
    expect(card.querySelector('[data-test="stat-clients"]')!.textContent!.trim()).toBe('6');
    // приховані «онлайн» і «очно» не виводяться різницею від підсумку (6 − 6 = 0) — лише заглушка
    expect(card.textContent).toContain('< 5');
    expect(card.textContent).not.toMatch(/\b0\b/);
  });

  it('розділ заходів: кількість і учасники за видом, мала група — «< 5»', async () => {
    const groups = [
      { enterpriseId: 'e1', enterprise: 'Тест-підприємство А', suppressed: false, display: null, events: 2, participants: 9,
        byKind: { training: { events: 2, participants: 9, suppressed: false }, webinar: { events: null, participants: null, suppressed: true } } },
      { enterpriseId: 'e2', enterprise: 'Тест-підприємство Б', suppressed: true, display: '< порогу', events: null, participants: null, byKind: null },
    ];
    const { el } = await setup(of({ ...stats, groups }));
    const cards = el.querySelectorAll('[data-test="group-enterprise"]');
    expect(cards.length).toBe(2);
    expect(cards[0].querySelector('[data-test="group-participants"]')?.textContent?.trim()).toBe('9');
    expect(cards[0].textContent).toContain('2 / 9');
    expect(cards[0].textContent).toContain('< 5');
    expect(cards[1].querySelector('[data-test="group-suppressed"]')).not.toBeNull();
  });
});
