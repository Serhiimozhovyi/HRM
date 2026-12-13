import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RecruitingService, RequisitionDto } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { RequisitionList } from './requisition-list';

function req(n: number, status: string, salary: number | null = 50000, salaryVisible = true): RequisitionDto {
  return {
    id: `id-${n}`, status, departmentId: 'd', departmentName: 'Відділ ІТ', staffingUnitId: 's',
    positionName: `Посада ${n}`, salary, salaryVisible, managerName: 'Керівник', createdAt: '2026-12-09T10:00:00Z',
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

  async function render(items: RequisitionDto[]): Promise<HTMLElement> {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]), provideTestI18n(), provideFakeAuth([]),
        { provide: RecruitingService, useValue: { listRequisitions: vi.fn().mockReturnValue(of({ items, nextCursor: null })) } },
      ],
    });
    const fixture = TestBed.createComponent(RequisitionList);
    await fixture.whenStable();
    return fixture.nativeElement;
  }

  it('без права на оклад колонки «Оклад» немає', async () => {
    const el = await render([req(1, 'draft', null, false)]);
    // Заголовки перекладаються до завантаження словника: у тесті це ключ або текст.
    expect(el.querySelector('thead')?.textContent).not.toMatch(/Оклад|columns\.salary/);
  });

  it('з правом порожній оклад показує «Не задано»', async () => {
    const el = await render([req(1, 'draft', null, true)]);
    expect(el.querySelector('thead')?.textContent).toMatch(/Оклад|columns\.salary/);
    expect(el.querySelector('tbody')?.textContent).toMatch(/Не задано|salaryNotSet/);
  });
});
