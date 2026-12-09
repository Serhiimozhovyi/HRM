import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RecruitingService, RequisitionDto } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { RequisitionList } from './requisition-list';

function req(n: number, status: string): RequisitionDto {
  return {
    id: `id-${n}`, status, departmentId: 'd', departmentName: 'Відділ ІТ', staffingUnitId: 's',
    positionName: `Посада ${n}`, salary: 50000, managerName: 'Керівник', createdAt: '2026-12-09T10:00:00Z',
  } as RequisitionDto;
}

describe('RequisitionList', () => {
  it('показує рядки зі статусами та підвантажує наступну сторінку за курсором', async () => {
    const list = vi.fn()
      .mockReturnValueOnce(of({ items: [req(1, 'draft'), req(2, 'approved')], nextCursor: 'c1' }))
      .mockReturnValueOnce(of({ items: [req(3, 'rejected')], nextCursor: null }));
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]), provideTestI18n(), provideFakeAuth(['recruiting.requisition.create']),
        { provide: RecruitingService, useValue: { listRequisitions: list } },
      ],
    });
    const fixture = TestBed.createComponent(RequisitionList);
    await fixture.whenStable();
    const el: HTMLElement = fixture.nativeElement;

    expect(el.querySelectorAll('tbody tr').length).toBe(2);
    expect(el.textContent).toContain('Чернетка');
    expect(el.textContent).toContain('Погоджено');
    expect(el.textContent).toContain('09.12.2026');
    expect(el.textContent).toContain('Нова заявка');

    (el.querySelector('.more-btn') as HTMLButtonElement).click();
    await fixture.whenStable();

    expect(list).toHaveBeenLastCalledWith({ cursor: 'c1', limit: 20 });
    expect(el.querySelectorAll('tbody tr').length).toBe(3);
    expect(el.querySelector('.more-btn')).toBeNull();
  });
});
