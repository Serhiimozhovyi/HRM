import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningNeedCalcDto, LearningNeedDto, LearningNeedRowDto } from 'api';
import { firstValueFrom, of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { Needs } from './needs';

const year = new Date().getFullYear();
const calc = (status: string, over: Partial<LearningNeedCalcDto> = {}): LearningNeedCalcDto => ({
  id: 'k1', year, courseId: null, status, requestedAt: '2026-12-14T10:00:00Z', calculatedAt: status === 'done' ? '2026-12-14T10:01:00Z' : null, failReason: null, ...over,
});
const row = (over: Partial<LearningNeedRowDto> = {}): LearningNeedRowDto => ({
  courseId: 'c1', courseTitle: 'Вигадана охорона праці', periodicityMonths: 12, enterpriseId: 'e1', enterpriseName: 'Вигадане підприємство', cluster: null,
  peopleCount: 4, coveredCount: 9, validCount: 5, ...over,
});
const need = (rows: LearningNeedRowDto[], partial = false): LearningNeedDto => ({ calc: calc('done'), rows, partial });

describe('ТЗ 8: потреба на рік', () => {
  const api = { listNeedCalcs: vi.fn(), getNeedCalc: vi.fn(), requestNeedCalc: vi.fn(), listNeedPeople: vi.fn() };

  beforeEach(() => {
    for (const f of Object.values(api)) f.mockReset();
  });
  afterEach(() => vi.restoreAllMocks());

  async function mount(permissions: string[] = ['development.events.manage']) {
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(permissions), { provide: DevelopmentService, useValue: api }] });
    await firstValueFrom(TestBed.inject(TranslocoService).load('uk'));
    const fixture = TestBed.createComponent(Needs);
    await fixture.whenStable();
    return { el: fixture.nativeElement as HTMLElement, stable: () => fixture.whenStable(), fixture };
  }
  const $ = (el: HTMLElement, sel: string) => el.querySelector<HTMLElement>(sel);

  it('без розрахунку пояснює, що робити, і ставить запит на обраний рік', async () => {
    api.listNeedCalcs.mockReturnValue(of({ items: [] }));
    api.requestNeedCalc.mockReturnValue(of(calc('running')));
    const { el, stable } = await mount();
    expect($(el, '[data-test="need-empty"]')?.textContent).toContain('Натисніть «Розрахувати»');
    $(el, '[data-test="need-calc"]')!.click();
    await stable();
    expect(api.requestNeedCalc).toHaveBeenCalledWith({ body: { year, courseId: null } });
  });

  it('роль зі звітом бачить пояснення без кнопки розрахунку', async () => {
    api.listNeedCalcs.mockReturnValue(of({ items: [] }));
    const { el } = await mount(['development.events.report']);
    expect($(el, '[data-test="need-calc"]')).toBeNull();
    expect($(el, '[data-test="need-empty"]')?.textContent).toContain('Його запускає адміністратор навчання');
  });

  it('показує кількості з розрахунку, кластер «не визначено» й суму', async () => {
    api.listNeedCalcs.mockReturnValue(of({ items: [calc('done')] }));
    api.getNeedCalc.mockReturnValue(of(need([row(), row({ courseId: 'c2', courseTitle: 'Вигадана пожежна безпека', peopleCount: 3 })])));
    const { el } = await mount();
    expect(api.getNeedCalc).toHaveBeenCalledWith({ calcId: 'k1' });
    expect(el.textContent).toContain('Вигадана охорона праці');
    expect($(el, '[data-test="need-cluster"]')?.textContent).toContain('не визначено');
    expect($(el, '[data-test="need-total"]')?.textContent).toContain('7');
    expect($(el, '[data-test="need-at"]')).not.toBeNull();
  });

  it('вужча область: застереження й прочерки замість охоплених', async () => {
    api.listNeedCalcs.mockReturnValue(of({ items: [calc('done')] }));
    api.getNeedCalc.mockReturnValue(of(need([row({ coveredCount: null, validCount: null })], true)));
    const { el } = await mount(['development.events.report']);
    expect($(el, '[data-test="need-partial"]')).not.toBeNull();
    expect(el.textContent).toContain('—');
  });

  it('розрахунок у процесі показує статус і попередній результат, опитує, поки не завершиться', async () => {
    // Опитування перехоплюємо, а не чекаємо: у тесті таймер викликається вручну.
    const polls: (() => void)[] = [];
    const real = globalThis.setTimeout;
    vi.spyOn(globalThis, 'setTimeout').mockImplementation(((fn: () => void, ms?: number, ...rest: unknown[]) =>
      ms === 4000 ? (polls.push(fn), 0) : real(fn, ms, ...rest)) as unknown as typeof setTimeout);
    api.listNeedCalcs.mockReturnValueOnce(of({ items: [calc('running', { id: 'k2' }), calc('done')] }));
    api.getNeedCalc.mockReturnValue(of(need([row()])));
    const { el, stable } = await mount();
    expect($(el, '[data-test="need-running"]')).not.toBeNull();
    expect($(el, '[data-test="need-previous"]')).not.toBeNull();
    expect($(el, '[data-test="need-calc"]')!.hasAttribute('disabled')).toBe(true);

    api.listNeedCalcs.mockReturnValue(of({ items: [calc('done', { id: 'k2' })] }));
    api.getNeedCalc.mockReturnValue(of({ ...need([row({ peopleCount: 6 })]), calc: calc('done', { id: 'k2' }) }));
    expect(polls).toHaveLength(1);
    polls[0]();
    await stable();
    expect($(el, '[data-test="need-running"]')).toBeNull();
    expect(api.getNeedCalc).toHaveBeenLastCalledWith({ calcId: 'k2' });
  });

  it('збій розрахунку пояснюється', async () => {
    api.listNeedCalcs.mockReturnValue(of({ items: [calc('failed')] }));
    const { el } = await mount();
    expect($(el, '[data-test="need-failed"]')).not.toBeNull();
  });

  it('клік по рядку відкриває поіменну розгортку з причиною', async () => {
    api.listNeedCalcs.mockReturnValue(of({ items: [calc('done')] }));
    api.getNeedCalc.mockReturnValue(of(need([row()])));
    api.listNeedPeople.mockReturnValue(of({
      items: [{ personId: 'p1', fullName: 'Вигаданий Працівник', departmentName: 'Вигаданий підрозділ', positionName: 'Тракторист', validUntil: null, reason: 'never' }], nextCursor: null,
    }));
    const { el, stable } = await mount();
    $(el, '[data-row="c1:e1"]')!.click();
    await stable();
    expect(api.listNeedPeople).toHaveBeenCalledWith({ calcId: 'k1', courseId: 'c1', enterpriseId: 'e1', cursor: undefined });
    expect(el.textContent).toContain('Вигаданий Працівник');
    expect(el.textContent).toContain('не проходив');
  });

  it('роль зі звітом не відкриває розгортку', async () => {
    api.listNeedCalcs.mockReturnValue(of({ items: [calc('done')] }));
    api.getNeedCalc.mockReturnValue(of(need([row()])));
    const { el, stable } = await mount(['development.events.report']);
    $(el, '[data-row="c1:e1"]')?.click();
    await stable();
    expect(api.listNeedPeople).not.toHaveBeenCalled();
  });

  it('порожній розрахунок пояснює причину й веде до видів навчання', async () => {
    api.listNeedCalcs.mockReturnValue(of({ items: [calc('done')] }));
    api.getNeedCalc.mockReturnValue(of(need([])));
    const { el } = await mount(['development.events.manage', 'development.catalog.manage']);
    expect($(el, '[data-test="need-no-rows"]')?.textContent).toContain('потреби немає');
    expect(el.querySelector('a[href="/development/training-types"]')).not.toBeNull();
  });

  it('вимкнений тогл (404) пояснює стан', async () => {
    api.listNeedCalcs.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    const { el } = await mount();
    expect($(el, '[data-test="need-off"]')?.textContent).toContain('вимкнено');
    expect($(el, '[data-test="need-calc"]')).toBeNull();
  });
});
