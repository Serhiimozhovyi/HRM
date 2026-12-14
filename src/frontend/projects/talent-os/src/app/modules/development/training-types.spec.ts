import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningTrainingTypeDto } from 'api';
import { firstValueFrom, of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { TrainingTypes } from './training-types';

const type = (id: string, over: Partial<LearningTrainingTypeDto> = {}): LearningTrainingTypeDto => ({
  courseId: id, title: `Вигаданий курс ${id}`, direction: 'safety', format: 'classroom', fromLms: false, status: 'active', isMandatory: false,
  periodicityMonths: null, defaultDurationHours: null, positionIds: [], categories: [], functions: [], enterpriseIds: [], version: 3, ...over,
});

describe('ТЗ 8: види навчання', () => {
  const api = { listTrainingTypes: vi.fn(), getTrainingTypeOptions: vi.fn(), updateTrainingType: vi.fn() };

  beforeEach(() => {
    for (const f of Object.values(api)) f.mockReset();
    api.getTrainingTypeOptions.mockReturnValue(of({
      positions: [{ value: 'pos1', label: 'Тракторист' }], categories: [{ value: 'Робітники', label: 'Робітники' }], functions: [], enterprises: [{ value: 'ent1', label: 'Вигадане підприємство' }],
    }));
  });

  async function mount() {
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(['development.catalog.manage']), { provide: DevelopmentService, useValue: api }] });
    await firstValueFrom(TestBed.inject(TranslocoService).load('uk'));
    const fixture = TestBed.createComponent(TrainingTypes);
    await fixture.whenStable();
    return { el: fixture.nativeElement as HTMLElement, stable: () => fixture.whenStable() };
  }
  const $ = (el: HTMLElement, sel: string) => el.querySelector<HTMLElement>(sel);

  it('порожній каталог пояснює, що спершу треба додати курси', async () => {
    api.listTrainingTypes.mockReturnValue(of({ items: [], nextCursor: null, mandatoryCount: 0 }));
    const { el } = await mount();
    expect($(el, '[data-test="tt-empty-catalog"]')?.textContent).toContain('Спершу додайте курси');
    expect($(el, '[data-test="tt-empty-filtered"]')).toBeNull();
  });

  it('без обов\'язкових видів показує підказку, що робити; фільтр без результатів — окремий порожній стан', async () => {
    api.listTrainingTypes.mockReturnValue(of({ items: [type('c1')], nextCursor: null, mandatoryCount: 0 }));
    const { el, stable } = await mount();
    expect($(el, '[data-test="tt-hint"]')?.textContent).toContain('позначте «Обов\'язковий вид навчання»');

    api.listTrainingTypes.mockReturnValue(of({ items: [], nextCursor: null, mandatoryCount: 0 }));
    const s = el.querySelector<HTMLSelectElement>('[data-test="tt-periodicity"]')!;
    s.value = 'once';
    s.dispatchEvent(new Event('change'));
    await stable();
    expect(api.listTrainingTypes).toHaveBeenLastCalledWith(expect.objectContaining({ periodicity: 'once' }));
    expect($(el, '[data-test="tt-empty-filtered"]')).not.toBeNull();
    $(el, '[data-test="tt-reset"]')!.click();
    await stable();
    expect(api.listTrainingTypes).toHaveBeenLastCalledWith(expect.objectContaining({ periodicity: undefined }));
  });

  it('показує періодичність і охоплення обов\'язкового виду', async () => {
    api.listTrainingTypes.mockReturnValue(of({ items: [type('c1', { isMandatory: true, periodicityMonths: 12, defaultDurationHours: 8, positionIds: ['pos1'] })], nextCursor: null, mandatoryCount: 1 }));
    const { el } = await mount();
    expect(el.textContent).toContain('раз на 12 міс.');
    expect(el.textContent).toContain('посад 1');
    expect($(el, '[data-test="tt-hint"]')).toBeNull();
  });

  it('позначає курс обов\'язковим з періодичністю й охопленням і зберігає з версією', async () => {
    api.listTrainingTypes.mockReturnValue(of({ items: [type('c1')], nextCursor: null, mandatoryCount: 0 }));
    api.updateTrainingType.mockReturnValue(of(type('c1', { isMandatory: true, periodicityMonths: 24 })));
    const { el, stable } = await mount();
    $(el, '[data-row="c1"]')!.click();
    await stable();
    ($(el, '[data-test="tt-is-mandatory"] input') ?? $(el, '[data-test="tt-is-mandatory"] button'))!.click();
    await stable();
    const months = el.querySelector<HTMLInputElement>('[data-test="tt-months"]')!;
    months.value = '24';
    months.dispatchEvent(new Event('input'));
    const positions = el.querySelector<HTMLSelectElement>('[data-test="tt-positionIds"]')!;
    positions.options[0].selected = true;
    positions.dispatchEvent(new Event('change'));
    await stable();
    $(el, '[data-test="tt-save"]')!.click();
    await stable();
    expect(api.updateTrainingType).toHaveBeenCalledWith({
      id: 'c1', body: expect.objectContaining({ isMandatory: true, periodicityMonths: 24, positionIds: ['pos1'], version: 3 }),
    });
  });

  it('без версії зі списку збереження не надсилається (перевірка паралельної зміни обов\'язкова)', async () => {
    api.listTrainingTypes.mockReturnValue(of({ items: [type('c1', { isMandatory: true, periodicityMonths: 12, version: undefined as unknown as number })], nextCursor: null, mandatoryCount: 1 }));
    const { el, stable } = await mount();
    $(el, '[data-row="c1"]')!.click();
    await stable();
    $(el, '[data-test="tt-save"]')!.click();
    await stable();
    expect(api.updateTrainingType).not.toHaveBeenCalled();
  });

  it('попереджає, що збереження замінює правила виду цілком', async () => {
    api.listTrainingTypes.mockReturnValue(of({ items: [type('c1', { isMandatory: true, periodicityMonths: 12 })], nextCursor: null, mandatoryCount: 1 }));
    const { el, stable } = await mount();
    $(el, '[data-row="c1"]')!.click();
    await stable();
    expect($(el, '[data-test="tt-form"]')?.textContent).toContain('замінює правила цього виду цілком');
  });

  it('некоректна періодичність блокує збереження', async () => {
    api.listTrainingTypes.mockReturnValue(of({ items: [type('c1', { isMandatory: true, periodicityMonths: 12 })], nextCursor: null, mandatoryCount: 1 }));
    const { el, stable } = await mount();
    $(el, '[data-row="c1"]')!.click();
    await stable();
    const months = el.querySelector<HTMLInputElement>('[data-test="tt-months"]')!;
    months.value = '200';
    months.dispatchEvent(new Event('input'));
    await stable();
    expect(el.querySelector<HTMLButtonElement>('[data-test="tt-save"]')!.disabled).toBe(true);
    expect(el.textContent).toContain('Від 1 до 120 місяців');
  });

  it('вимкнений тогл (404) пояснює стан замість таблиці', async () => {
    api.listTrainingTypes.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    const { el } = await mount();
    expect($(el, '[data-test="tt-off"]')?.textContent).toContain('вимкнено');
    expect($(el, '[data-test="tt-filters"]')).toBeNull();
  });
});
