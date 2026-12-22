import { TestBed } from '@angular/core/testing';
import { RecruitingService } from 'api';
import { of } from 'rxjs';
import { provideTestI18n } from '../../../../testing/test-providers';
import { RequisitionTemplates } from './requisition-templates';

const template = { id: 't1', name: 'Сезонний працівник', isActive: true, fields: { description: 'Опис', custom: [{ label: 'Сезон', value: '', required: true }] } };

async function render() {
  const api = {
    listRequisitionTemplates: vi.fn(() => of([template])),
    createRequisitionTemplate: vi.fn(() => of(template)),
    updateRequisitionTemplate: vi.fn(() => of(template)),
  };
  TestBed.configureTestingModule({ providers: [provideTestI18n(), { provide: RecruitingService, useValue: api }] });
  const fixture = TestBed.createComponent(RequisitionTemplates);
  await fixture.whenStable();
  return { fixture, api, el: fixture.nativeElement as HTMLElement };
}

describe('RequisitionTemplates (БВ-2)', () => {
  it('відкриває шаблон із додатковими полями й зберігає його без втрати змісту', async () => {
    const { fixture, api, el } = await render();
    el.querySelector<HTMLButtonElement>('.list button')!.click();
    await fixture.whenStable();
    expect(el.querySelector<HTMLInputElement>('[data-test="custom-label"]')!.value).toBe('Сезон');
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    expect(api.updateRequisitionTemplate).toHaveBeenCalledWith({
      id: 't1', body: { name: 'Сезонний працівник', isActive: true, fields: { ...template.fields, vacancyType: 'permanent', reservationNeeded: false } },
    });
  });

  it('без назви шаблон не зберігається й показано помилку', async () => {
    const { fixture, api, el } = await render();
    el.querySelector<HTMLButtonElement>('[data-test="create"]')!.click();
    await fixture.whenStable();
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    await fixture.whenStable();
    expect(api.createRequisitionTemplate).not.toHaveBeenCalled();
    expect(el.textContent).toContain("Обов'язкове поле");
  });
});
