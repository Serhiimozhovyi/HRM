import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RecruitingService, RequisitionDto } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { ListMemory } from '../../../core/list-state';
import { RequisitionDetail } from './requisition-detail';

function req(status: string, vacancyType: string): RequisitionDto {
  return {
    id: 'r1', status, departmentId: 'd', departmentName: 'Відділ ІТ', staffingUnitId: 's', positionName: 'Посада',
    salary: null, salaryVisible: false, managerName: 'Керівник', createdAt: '2026-12-09T10:00:00Z',
    decisionComment: 'Коментар рішення', fields: { vacancyType },
  } as unknown as RequisitionDto;
}

async function render(r: RequisitionDto): Promise<HTMLElement> {
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]), provideTestI18n(), provideFakeAuth([]), ListMemory,
      { provide: RecruitingService, useValue: { getRequisition: () => of(r) } },
    ],
  });
  const fixture = TestBed.createComponent(RequisitionDetail);
  fixture.componentRef.setInput('id', 'r1');
  await fixture.whenStable();
  return fixture.nativeElement;
}

describe('RequisitionDetail', () => {
  it('погоджена заявка: коментар підписано «Коментар погодження»', async () => {
    const el = await render(req('approved', 'permanent'));
    expect(el.querySelector('[data-test="decision-comment-label"]')?.textContent).toContain('Коментар погодження');
    expect(el.textContent).not.toContain('Причина відхилення');
  });

  it('відхилена заявка: коментар підписано «Причина відхилення»', async () => {
    const el = await render(req('rejected', 'permanent'));
    expect(el.querySelector('[data-test="decision-comment-label"]')?.textContent).toContain('Причина відхилення');
  });

  it.each([
    ['new', 'Нова посада'], ['permanent', 'Постійна'], ['temporary', 'Тимчасова'],
    ['maternity', 'На час декретної відпустки'], ['replacement_of_mobilized', 'Заміщення мобілізованого'],
  ])('тип вакансії %s показано текстом, а не ключем', async (type, label) => {
    const el = await render(req('approved', type));
    const text = el.querySelector('[data-test="requisition-fields"]')?.textContent ?? '';
    expect(text).toContain(label);
    expect(text).not.toContain('requisitions.vacancyType');
  });
});

function advertReq(over: Partial<RequisitionDto> = {}): RequisitionDto {
  return {
    id: 'r1', status: 'submitted', departmentId: 'd', departmentName: 'Відділ ІТ', staffingUnitId: 's',
    positionName: 'Аналітик', salary: null, salaryVisible: false, managerName: 'Керівник', headcount: 1, fields: {},
    createdAt: '2026-12-09T10:00:00Z', advertSalaryMin: 28000, advertSalaryMax: 35000, advertSalaryNote: 'до оподаткування',
    canEditAdvertSalary: false, ...over,
  } as RequisitionDto;
}

async function renderAdvert(dto: RequisitionDto, setAdvert = vi.fn()) {
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]), provideTestI18n(), provideFakeAuth(['recruiting.requisition.read']), ListMemory,
      { provide: RecruitingService, useValue: { getRequisition: () => of(dto), setRequisitionAdvertSalary: setAdvert } },
    ],
  });
  const fixture = TestBed.createComponent(RequisitionDetail);
  fixture.componentRef.setInput('id', 'r1');
  await fixture.whenStable();
  return { el: fixture.nativeElement as HTMLElement, fixture, setAdvert };
}

describe('RequisitionDetail — вилка для оголошення (Q-282)', () => {
  it('рекрутер бачить вилку текстом без форми й без окладу', async () => {
    const { el } = await renderAdvert(advertReq());
    expect(el.querySelector('[data-test="advert-text"]')?.textContent).toContain('28 000–35 000 грн (до оподаткування)');
    expect(el.querySelector('[data-test="advert-save"]')).toBeNull();
    expect(el.textContent).not.toContain('Оклад');
  });

  it('C&B чи керівник найму редагує вилку; мінімум понад максимум не надсилається', async () => {
    const setAdvert = vi.fn().mockReturnValue(of(advertReq({ canEditAdvertSalary: true, advertSalaryMin: 30000, advertSalaryMax: 36000, advertSalaryNote: null })));
    const { el, fixture } = await renderAdvert(advertReq({ canEditAdvertSalary: true, salaryVisible: true, salary: 32000 }), setAdvert);
    const min = el.querySelector('[data-test="advert-min"]') as HTMLInputElement;
    const max = el.querySelector('[data-test="advert-max"]') as HTMLInputElement;
    expect(min.value).toBe('28000');

    min.value = '40000'; min.dispatchEvent(new Event('input'));
    max.value = '30000'; max.dispatchEvent(new Event('input'));
    (el.querySelector('[data-test="advert-save"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(setAdvert).not.toHaveBeenCalled();
    expect(el.querySelector('[data-test="advert-error"]')?.textContent).toContain('Мінімум не може перевищувати максимум');

    min.value = '30000'; min.dispatchEvent(new Event('input'));
    max.value = '36000'; max.dispatchEvent(new Event('input'));
    const note = el.querySelector('[data-test="advert-note"]') as HTMLInputElement;
    note.value = ''; note.dispatchEvent(new Event('input'));
    (el.querySelector('[data-test="advert-save"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(setAdvert).toHaveBeenCalledWith({ id: 'r1', body: { min: 30000, max: 36000, note: null } });
  });
});
