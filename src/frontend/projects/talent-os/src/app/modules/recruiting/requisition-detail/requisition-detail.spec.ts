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
