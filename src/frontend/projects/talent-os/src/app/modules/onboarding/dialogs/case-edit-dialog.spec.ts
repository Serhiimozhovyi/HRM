import { TestBed } from '@angular/core/testing';
import { OnboardingService } from 'api';
import { of } from 'rxjs';
import { provideTestI18n } from '../../../../testing/test-providers';
import { card } from '../../../../testing/onboarding-fixtures';
import { CaseEditDialog } from './case-edit-dialog';

describe('CaseEditDialog', () => {
  const update = vi.fn(() => of(card()));

  function open(over: Parameters<typeof card>[0]) {
    update.mockClear();
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), { provide: OnboardingService, useValue: { updateOnboardingCase: update, searchOnboardingPeople: () => of([]) } }],
    });
    const fixture = TestBed.createComponent(CaseEditDialog);
    fixture.componentRef.setInput('card', card(over));
    return { fixture, el: document.body };
  }
  const save = (el: HTMLElement) => (el.querySelector('[data-test="edit-save"]') as HTMLButtonElement).click();
  const type = (el: HTMLElement, test: string, v: string) => {
    const input = el.querySelector(`input[data-test="${test}"], [data-test="${test}"] input`) as HTMLInputElement;
    input.value = v; input.dispatchEvent(new Event('input'));
  };

  it('рекрутер: без email, наставника й паперового режиму; кінець ВТ заблоковано й не передається', async () => {
    const { fixture, el } = open({ canManage: false });
    await fixture.whenStable();
    expect(el.querySelector('[data-test="edit-email"]')).toBeNull();
    expect(el.querySelector('[data-test="edit-paper"]')).toBeNull();
    expect((el.querySelector('[data-test="edit-end"] input') as HTMLInputElement).disabled).toBe(true);
    type(el, 'edit-address', 'вул. Інша Вигадана, 2');
    save(el);
    await fixture.whenStable();
    expect(update).toHaveBeenCalledWith({ id: 'c1', body: expect.objectContaining({
      workAddress: 'вул. Інша Вигадана, 2', probationEndDate: null, personalEmail: null, paperMode: null,
    }) });
  });

  it('кадровик: змінений email і кінець ВТ передаються; некоректний email не надсилається', async () => {
    const { fixture, el } = open({ canManage: true });
    await fixture.whenStable();
    type(el, 'edit-email', 'не-email');
    save(el);
    await fixture.whenStable();
    expect(update).not.toHaveBeenCalled();

    type(el, 'edit-email', 'new.nc@example.test');
    type(el, 'edit-end', '2027-04-01');
    save(el);
    await fixture.whenStable();
    expect(update).toHaveBeenCalledWith({ id: 'c1', body: expect.objectContaining({
      personalEmail: 'new.nc@example.test', probationEndDate: '2027-04-01', paperMode: false,
    }) });
  });

  it('після виходу кінець ВТ змінюється лише рішенням: поле заблоковане навіть кадровику, збережене значення не перезаписується', async () => {
    const { fixture, el } = open({ canManage: true, status: 'probation', probationEndDate: '2027-05-01' });
    await fixture.whenStable();
    expect((el.querySelector('[data-test="edit-end"] input') as HTMLInputElement).disabled).toBe(true);
    save(el);
    await fixture.whenStable();
    expect(update).toHaveBeenCalledWith({ id: 'c1', body: expect.objectContaining({ probationEndDate: null, personalEmail: null }) });
  });
});
