import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { HrRequestsService, OffboardingService, OrgService } from 'api';
import { of, throwError } from 'rxjs';
import { hrCard, hrTypes, noActions } from '../../../testing/hr-request-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { showProblem } from './hr-requests-common';
import { RequestCard } from './request-card';
import { RequestForm } from './request-form';

const tick = () => new Promise<void>((r) => setTimeout(r));
const person = { personId: 'p1', employmentId: 'e1', fullName: 'Працівник Вигаданий', positionName: 'Агроном', departmentId: 'd1', departmentName: 'Комерційний департамент' };
const set = (el: HTMLElement, sel: string, v: string, ev = 'input') => { const i = el.querySelector(sel) as HTMLInputElement; i.value = v; i.dispatchEvent(new Event(ev)); };
const $ = (el: ParentNode, sel: string) => el.querySelector<HTMLElement>(sel);

describe('Форма запиту: пряме подання, чернетка без автозбереження (F-602)', () => {
  const create = vi.fn();
  const update = vi.fn();
  const submit = vi.fn();
  const getHrRequest = vi.fn();

  function setup(inputs: Record<string, string> = {}) {
    for (const f of [create, update, submit, getHrRequest]) f.mockReset();
    create.mockReturnValue(of(hrCard({ status: 'draft', actions: { ...noActions, canSubmit: true, canEdit: true } })));
    update.mockReturnValue(of(hrCard({ status: 'draft' })));
    submit.mockReturnValue(of(hrCard()));
    getHrRequest.mockReturnValue(of(hrCard({ status: 'draft', version: 2 })));
    TestBed.configureTestingModule({ providers: [
      provideRouter([]), provideTestI18n(), provideFakeAuth(['hradmin.request.create', 'hradmin.request.read', 'org.department.read']),
      { provide: HrRequestsService, useValue: {
        listHrRequestTypes: () => of(hrTypes()), listHrRequestPeople: () => of({ items: [person], nextCursor: null }),
        createHrRequest: create, updateHrRequest: update, submitHrRequest: submit, getHrRequest,
      } },
      { provide: OrgService, useValue: { listDepartments: () => of([]) } },
    ] });
    const nav = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const fixture = TestBed.createComponent(RequestForm);
    for (const [k, v] of Object.entries(inputs)) fixture.componentRef.setInput(k, v);
    return { fixture, nav, el: fixture.nativeElement as HTMLElement };
  }
  async function fillTraining(el: HTMLElement, f: { whenStable: () => Promise<unknown> }) {
    (el.querySelector('[data-test="subject-search"]') as HTMLInputElement).value = 'Пр';
    set(el, '[data-test="subject-search"]', 'Працівник');
    await new Promise((r) => setTimeout(r, 300));
    await f.whenStable();
    $(el, '[data-test="subject-option"]')!.click();
    set(el, '[data-test="field-program"]', 'Вигадана програма');
    set(el, '[data-test="field-format"]', 'online', 'change');
    set(el, '[data-test="field-dateFrom"] input', '2026-12-20');
    set(el, '[data-test="field-goal"]', 'Вигадана мета');
  }

  it('F-602/1: редагування полів нічого не зберігає (автозбереження немає); «Зберегти чернетку» створює чернетку без подання', async () => {
    const { fixture, el } = setup({ type: 'training' });
    await fixture.whenStable();
    await fillTraining(el, fixture);
    await tick();
    expect(create).not.toHaveBeenCalled();
    expect(update).not.toHaveBeenCalled();
    $(el, '[data-test="form-save"]')!.click();
    await fixture.whenStable();
    expect(create).toHaveBeenCalledTimes(1);
    expect(submit).not.toHaveBeenCalled();
    expect($(el, '[data-test="form-save"]')!.textContent).toContain('Зберегти чернетку');
  });

  it('F-602/2: «Подати запит» — пряме подання: створення й подання одним кліком, перехід до запиту', async () => {
    const { fixture, nav, el } = setup({ type: 'training' });
    await fixture.whenStable();
    await fillTraining(el, fixture);
    $(el, '[data-test="form-submit"]')!.click();
    await fixture.whenStable();
    expect(create).toHaveBeenCalledTimes(1);
    expect(submit).toHaveBeenCalledWith({ id: 'r1' }, expect.anything());
    expect(nav).toHaveBeenCalledWith(['/hr-requests', 'r1']);
  });

  it('помилки обов\'язкових полів зв\'язані з контролем через aria-describedby', async () => {
    const { fixture, el } = setup({ type: 'training' });
    await fixture.whenStable();
    $(el, '[data-test="form-submit"]')!.click();
    await fixture.whenStable();
    const program = $(el, '[data-test="field-program"]')!;
    expect(program.getAttribute('aria-invalid')).toBe('true');
    expect(document.getElementById(program.getAttribute('aria-describedby')!)?.textContent).toContain('Обов\'язкове поле');
    expect(create).not.toHaveBeenCalled();
  });

  it('F-602/3: звільнення — підтвердження, початковий фокус на «Скасувати»; скасування нічого не надсилає', async () => {
    const { fixture, el } = setup({ type: 'dismissal', personId: 'p1', search: 'Працівник' });
    await fixture.whenStable();
    set(el, '[data-test="field-lastDay"] input', '2026-12-30');
    set(el, '[data-test="field-initiative"]', 'employee', 'change');
    $(el, '[data-test="form-submit"]')!.click();
    await fixture.whenStable();
    await tick();
    const cancel = $(el, '[data-test="dialog-cancel"]')!;
    expect(cancel.textContent).toContain('Скасувати');
    expect(document.activeElement).toBe(cancel);
    cancel.click();
    await fixture.whenStable();
    expect($(el, 'app-request-dialog')).toBeNull();
    expect(create).not.toHaveBeenCalled();
    expect(submit).not.toHaveBeenCalled();
  });

  it('F-601/форма: 409 при збереженні чернетки — «Запит змінився. Перегляньте актуальний стан», чернетка перечитується', async () => {
    const { fixture, el } = setup({ id: 'r1' });
    getHrRequest.mockReturnValue(of(hrCard({ status: 'draft', typeCode: 'training', form: { program: 'Вигадана програма' } })));
    await fixture.whenStable();
    update.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409 })));
    const reads = getHrRequest.mock.calls.length;
    $(el, '[data-test="form-save"]')!.click();
    await fixture.whenStable();
    await tick();
    const msg = $(el, '[data-test="form-conflict"]')!;
    expect(msg.textContent).toContain('Запит змінився. Перегляньте актуальний стан');
    expect(getHrRequest.mock.calls.length).toBeGreaterThan(reads);
    expect($(el, '[data-test="form-save"]')!.getAttribute('aria-describedby')).toBe('form-conflict');
  });

  it('409 при збереженні не стирає введене: оновлюється лише версія, повторне збереження йде з новою версією', async () => {
    const { fixture, el } = setup({ id: 'r1' });
    getHrRequest.mockReturnValue(of(hrCard({ status: 'draft', typeCode: 'training', form: { program: 'Стара програма' }, version: 1 })));
    await fixture.whenStable();
    set(el, '[data-test="field-program"]', 'Моя нова програма');
    update.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 409 })));
    getHrRequest.mockReturnValue(of(hrCard({ status: 'draft', typeCode: 'training', form: { program: 'Чужа програма' }, version: 5 })));
    $(el, '[data-test="form-save"]')!.click();
    await fixture.whenStable();
    await tick();
    expect(($(el, '[data-test="field-program"]') as HTMLInputElement).value).toBe('Моя нова програма');
    $(el, '[data-test="form-save"]')!.click();
    await fixture.whenStable();
    expect(update).toHaveBeenLastCalledWith(expect.objectContaining({ body: expect.objectContaining({ version: 5, form: expect.objectContaining({ program: 'Моя нова програма' }) }) }), expect.anything());
  });
});

describe('Картка запиту: оклад, 409, фокус', () => {
  const api = { getHrRequest: vi.fn(), claimHrRequest: vi.fn(), decideHrRequest: vi.fn(), completeHrRequest: vi.fn(), cancelHrRequest: vi.fn(), submitHrRequest: vi.fn(), deleteHrRequest: vi.fn() };

  function setup(card = hrCard()) {
    for (const f of Object.values(api)) f.mockReset();
    api.getHrRequest.mockReturnValue(of(card));
    TestBed.configureTestingModule({ providers: [
      provideRouter([]), provideTestI18n(), provideFakeAuth(['hradmin.request.read']),
      { provide: HrRequestsService, useValue: api }, { provide: OrgService, useValue: { listDepartments: () => of([]) } },
      { provide: OffboardingService, useValue: { listExitCases: () => of({ items: [], nextCursor: null }) } },
    ] });
    const fixture = TestBed.createComponent(RequestCard);
    fixture.componentRef.setInput('id', 'r1');
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }

  it('оклад: у формі ініціатора (без дій погодження) видно, у погоджувача й виконавця — ні (Q-210)', async () => {
    const a = setup(hrCard({ actions: { ...noActions, canCancel: true, canCopy: true } }));
    await a.fixture.whenStable();
    expect($(a.el, '[data-test="value-newSalary"]')).not.toBeNull();

    // Закритий запит без дій (чужий для читача): окладу немає ні в кого, крім ініціатора.
    TestBed.resetTestingModule();
    const closed = setup(hrCard({ status: 'done', actions: noActions }));
    await closed.fixture.whenStable();
    expect($(closed.el, '[data-test="value-newSalary"]')).toBeNull();
    expect(closed.el.textContent).not.toMatch(/12\s?345/);

    for (const flag of ['canDecide', 'canClaim', 'canDone'] as const) {
      TestBed.resetTestingModule();
      const b = setup(hrCard({ actions: { ...noActions, [flag]: true } }));
      await b.fixture.whenStable();
      expect($(b.el, '[data-test="value-newSalary"]')).toBeNull();
      expect(b.el.textContent).not.toMatch(/12\s?345/);
      expect($(b.el, '[data-test="value-effectiveDate"]')).not.toBeNull();
    }
  });

  it('409 на рішенні: «Запит змінився…», картка перечитується, кнопки рішення зникають; повідомлення має фокус і зв\'язане з діями', async () => {
    const { fixture, el } = setup(hrCard({ actions: { ...noActions, canDecide: true } }));
    await fixture.whenStable();
    api.decideHrRequest.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409 })));
    api.getHrRequest.mockReturnValue(of(hrCard({ status: 'approved', actions: noActions })));
    $(el, '[data-test="act-approve"]')!.click();
    await fixture.whenStable();
    $(el, '[data-test="dialog-confirm"]')!.click();
    await fixture.whenStable();
    await tick();
    await fixture.whenStable();
    const msg = $(el, '[data-test="request-conflict"]')!;
    expect(msg.textContent).toContain('Запит змінився. Перегляньте актуальний стан');
    expect(document.activeElement).toBe(msg);
    expect($(el, '[data-test="request-actions"]')!.getAttribute('aria-describedby')).toBe('request-conflict');
    expect($(el, '[data-test="act-approve"]')).toBeNull();
    expect(api.getHrRequest).toHaveBeenCalledTimes(2);
  });

  it('після успішної дії діалог закрито, а фокус — на заголовку картки', async () => {
    const { fixture, el } = setup(hrCard({ actions: { ...noActions, canDecide: true } }));
    await fixture.whenStable();
    api.decideHrRequest.mockReturnValue(of(hrCard({ status: 'approved', actions: noActions })));
    $(el, '[data-test="act-approve"]')!.click();
    await fixture.whenStable();
    $(el, '[data-test="dialog-confirm"]')!.click();
    await fixture.whenStable();
    await tick();
    expect(document.activeElement).toBe($(el, '[data-test="request-title"]'));
  });

  it('видалення чернетки: початковий фокус діалогу на «Скасувати»', async () => {
    const { fixture, el } = setup(hrCard({ status: 'draft', actions: { ...noActions, canDelete: true } }));
    await fixture.whenStable();
    $(el, '[data-test="act-delete"]')!.click();
    await fixture.whenStable();
    await tick();
    expect(document.activeElement).toBe($(el, '[data-test="dialog-cancel"]'));
  });
});

describe('showProblem: спільний показ помилок тихих запитів', () => {
  const run = (status: number, error: unknown = null) => {
    const toast = { error: vi.fn() };
    const i18n = { translate: (k: string) => k };
    showProblem(toast as never, i18n as never, new HttpErrorResponse({ status, error }));
    return toast.error;
  };
  it('title і detail з ProblemDetails; інакше текст за кодом: 0 — мережа, 403, 404, решта', () => {
    expect(run(422, { title: 'Некоректно', detail: 'Деталі' })).toHaveBeenCalledWith('Некоректно', 'Деталі');
    expect(run(0)).toHaveBeenCalledWith('errors.network', undefined);
    expect(run(403)).toHaveBeenCalledWith('errors.forbidden', undefined);
    expect(run(404)).toHaveBeenCalledWith('errors.notFound', undefined);
    expect(run(500)).toHaveBeenCalledWith('errors.generic', undefined);
  });
});
