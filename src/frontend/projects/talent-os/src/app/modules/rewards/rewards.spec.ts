import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { CompensationService, RewardFiguresDto, RewardRowDto } from 'api';
import { of, throwError } from 'rxjs';
import { UiToastService } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { MyRewards } from './my-rewards';
import { RewardFeatures } from './reward-features';
import { RewardsPage } from './rewards-page';

// Лише вигадані дані.
const figures = (over: Partial<RewardFiguresDto> = {}): RewardFiguresDto =>
  ({ monthlySalary: 30000, salaryTotal: 340000, months: 12, courses: 2, learningMinutes: 150, parts: [], missing: ['bonus', 'insurance', 'benefit'], ...over });
const row = (id: string, over: Partial<RewardRowDto> = {}): RewardRowDto =>
  ({ employmentId: id, fullName: `Вигаданий ${id}`, departmentName: 'Поле', positionName: 'Агроном', sentAt: null, openedAt: null, ...over });
const problem = (status: number, title = 'Заголовок') => throwError(() => new HttpErrorResponse({ status, error: { title } }));

const api = { listRewards: vi.fn(), searchRewards: vi.fn(), previewReward: vi.fn(), sendRewards: vi.fn(), listMyRewards: vi.fn(), openMyReward: vi.fn(),
  importRewards: vi.fn(), listRewardImports: vi.fn(), getRewardImportTemplate: vi.fn() };
const toast = { success: vi.fn(), error: vi.fn() };
const $ = (el: HTMLElement, test: string) => el.querySelector<HTMLElement>(`[data-test="${test}"]`);

beforeEach(() => {
  for (const f of [...Object.values(api), toast.success, toast.error]) f.mockReset();
  api.listRewards.mockReturnValue(of({ year: 2025, items: [row('a'), row('b')], nextCursor: null }));
  api.previewReward.mockReturnValue(of({ employee: row('a'), year: 2025, current: figures(), sent: null }));
  api.sendRewards.mockReturnValue(of({ sent: 1, skipped: 1 }));
  TestBed.configureTestingModule({
    providers: [provideTestI18n(), provideFakeAuth(['comp.salary.read', 'comp.import']), provideRouter([]), { provide: CompensationService, useValue: api }, { provide: UiToastService, useValue: toast }],
  });
});

async function page() {
  const f = TestBed.createComponent(RewardsPage);
  await f.whenStable();
  return { f, el: f.nativeElement as HTMLElement };
}

describe('Ваша загальна винагорода: C&B (БВ-10)', () => {
  it('без права завантаження вкладки імпорту немає', async () => {
    TestBed.overrideProvider(AuthService, { useValue: { hasPermission: (p: string) => p === 'comp.salary.read' } });
    const { el } = await page();
    expect(el.querySelectorAll('[role="tab"]').length).toBe(1);
  });

  it('надсилає вибраним лише після підтвердження і каже, скількох пропущено', async () => {
    const { f, el } = await page();
    expect(($(el, 'rewards-send') as HTMLButtonElement).disabled).toBe(true);
    $(el, 'rewards-all')!.click();
    await f.whenStable();
    $(el, 'rewards-send')!.click();
    await f.whenStable();
    expect(api.sendRewards).not.toHaveBeenCalled();
    $(document.body, 'rewards-confirm')!.click();
    await f.whenStable();
    expect(api.sendRewards).toHaveBeenCalledWith({ body: { year: expect.any(Number), employmentIds: ['a', 'b'] } }, expect.anything());
    expect(toast.success.mock.calls[0][0]).toContain('1');
    expect(api.listRewards).toHaveBeenCalledTimes(2);
  });

  it('перегляд показує цифри, частини без даних і зміну після надсилання', async () => {
    api.previewReward.mockReturnValue(of({ employee: row('a'), year: 2025, current: figures(), sent: figures({ salaryTotal: 300000 }) }));
    const { f, el } = await page();
    $(el, 'rewards-open')!.click();
    await f.whenStable();
    const text = document.body.textContent!.replace(/\s/g, ' ');
    expect(text).toContain('340 000 ₴');
    expect(text).toContain('2,5');
    expect(document.body.querySelectorAll('[data-test="reward-missing"]').length).toBe(3);
    expect($(document.body, 'rewards-changed')).not.toBeNull();
  });

  it('показує премію й страхування з файлу; іншої складової немає — «Даних ще немає»; зміна складових помітна', async () => {
    const parts = [{ article: 'bonus', name: 'Річна премія', amount: 12000 }, { article: 'insurance', name: 'ДМС', amount: 8000 }];
    api.previewReward.mockReturnValue(of({ employee: row('a'), year: 2025, current: figures({ parts, missing: ['benefit'] }), sent: figures() }));
    const { f, el } = await page();
    $(el, 'rewards-open')!.click();
    await f.whenStable();
    const text = document.body.textContent!.replace(/\s/g, ' ');
    expect(text).toContain('12 000 ₴');
    expect(text).toContain('до вирахування податків');
    expect(document.body.querySelectorAll('[data-test="reward-part"]').length).toBe(2);
    expect(document.body.querySelectorAll('[data-test="reward-missing"]').length).toBe(1);
    expect($(document.body, 'rewards-changed')).not.toBeNull();
  });

  it('файл премій: з помилкою рядка застосувати не можна, без помилок — після перевірки', async () => {
    const report = (over = {}) => of({ importId: 'i', dryRun: true, applied: false, years: [2025], rows: 1, people: 1, existing: 0, lost: 0, rejected: 0, errors: [], ...over });
    api.listRewardImports.mockReturnValue(of({ items: [], nextCursor: null }));
    api.importRewards.mockReturnValueOnce(report({ rejected: 1, errors: [{ row: 3, extRef: 'T-1', code: 'person_not_found' }] })).mockReturnValueOnce(report()).mockReturnValue(report({ dryRun: false, applied: true }));
    const { f, el } = await page();
    el.querySelectorAll<HTMLElement>('[role="tab"]')[1].click();
    for (let i = 0; i < 3; i++) { await new Promise((r) => setTimeout(r)); await f.whenStable(); }
    const input = $(el, 'import-file') as HTMLInputElement;
    const file = new File(['[]'], 'test.json');
    Object.defineProperty(input, 'files', { value: { item: () => file }, configurable: true });
    input.dispatchEvent(new Event('change'));
    const click = async (t: string) => { $(el, t)!.click(); await f.whenStable(); };
    await click('import-check');
    expect($(el, 'import-row-error')!.textContent).toContain('Особу не знайдено');
    expect(($(el, 'import-apply') as HTMLButtonElement).disabled).toBe(true);
    await click('import-check');
    await click('import-apply');
    expect(api.importRewards.mock.calls.map((c) => c[0])).toEqual([{ body: { file }, dryRun: true }, { body: { file }, dryRun: true }, { body: { file } }]);
    expect(toast.success).toHaveBeenCalled();
  });

  it('пошук за ПІБ іде в тілі запиту', async () => {
    api.searchRewards.mockReturnValue(of({ year: 2025, items: [row('b')], nextCursor: null }));
    const { f, el } = await page();
    const input = $(el, 'search') as HTMLInputElement;
    input.value = 'Вигаданий';
    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
    await f.whenStable();
    expect(api.searchRewards).toHaveBeenCalledWith({ body: { year: expect.any(Number), query: 'Вигаданий' } }, expect.anything());
    expect(el.querySelectorAll('[data-test="rewards-pick"]').length).toBe(1);
  });

  it('вимкнений тогл і конфлікт надсилання', async () => {
    api.sendRewards.mockReturnValue(problem(409, 'Оновіть список.'));
    const { f, el } = await page();
    ($(el, 'rewards-pick') as HTMLInputElement).click();
    await f.whenStable();
    $(el, 'rewards-send')!.click();
    await f.whenStable();
    $(document.body, 'rewards-confirm')!.click();
    await f.whenStable();
    expect(toast.error).toHaveBeenCalledWith('Оновіть список.');
    api.listRewards.mockReturnValue(problem(404));
    const off = await page();
    expect($(off.el, 'rewards-off')).not.toBeNull();
  });
});

describe('Моя винагорода (БВ-10)', () => {
  const mount = async () => {
    const f = TestBed.createComponent(MyRewards);
    await f.whenStable();
    return f.nativeElement as HTMLElement;
  };

  it('відкриває останній рік', async () => {
    api.listMyRewards.mockReturnValue(of([{ id: 'r2', year: 2025, sentAt: '2026-01-10T08:00:00Z', openedAt: null }, { id: 'r1', year: 2024, sentAt: '2025-01-10T08:00:00Z', openedAt: null }]));
    api.openMyReward.mockReturnValue(of({ id: 'r2', year: 2025, positionName: 'Агроном', departmentName: 'Поле', sentAt: '2026-01-10T08:00:00Z', figures: figures({ courses: null, learningMinutes: null }) }));
    const el = await mount();
    expect(api.openMyReward).toHaveBeenCalledWith({ id: 'r2' }, expect.anything());
    expect($(el, 'my-reward')!.textContent).toContain('2025');
    expect($(el, 'reward-learning')!.textContent).toContain('Даних ще немає');
  });

  it('порожньо, вимкнено й помилка', async () => {
    api.listMyRewards.mockReturnValue(of([]));
    expect($(await mount(), 'my-rewards-empty')).not.toBeNull();
    api.listMyRewards.mockReturnValue(problem(404));
    expect($(await mount(), 'my-rewards-off')).not.toBeNull();
    api.listMyRewards.mockReturnValue(problem(500));
    expect($(await mount(), 'my-rewards-error')).not.toBeNull();
  });

  it('пункт меню є, лише коли мені щось надіслано', async () => {
    api.listMyRewards.mockReturnValue(of([]));
    const features = TestBed.inject(RewardFeatures);
    await features.load();
    expect([features.on(), features.hasOwn()]).toEqual([true, false]);
  });
});
