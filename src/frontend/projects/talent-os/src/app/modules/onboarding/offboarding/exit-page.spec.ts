import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { FilesService, OffboardingService, OnboardingService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { exitCard, exitReference, exitTask, interviews } from '../../../../testing/offboarding-fixtures';
import { ExitPage } from './exit-page';

const HR = ['offboarding.case.read', 'offboarding.case.manage', 'offboarding.reason.read', 'onboarding.plan.edit', 'onboarding.task.complete', 'onboarding.task.approve', 'offboarding.interview.respond'];
const MANAGER = ['offboarding.case.read', 'onboarding.plan.edit', 'onboarding.task.complete', 'offboarding.interview.respond'];

describe('ExitPage', () => {
  const api = {
    getExitCase: vi.fn(), getExitReference: () => of(exitReference()), getExitHistory: () => of([{ id: 'h1', kind: 'created', at: '2026-12-10T10:00:00Z', actorName: 'Кадровик', actorUserId: null, data: {} }]),
    confirmExitByManager: vi.fn(), ackExitOrder: vi.fn(), ackExitSettlement: vi.fn(), ackExitArchive: vi.fn(), closeExitCase: vi.fn(), cancelExitCase: vi.fn(), setExitReason: vi.fn(),
    updateExitCase: vi.fn(), getExitInterviews: vi.fn(), getExitForm: vi.fn(), submitExitInterview: vi.fn(), remindExitAssignees: vi.fn(),
  };
  const onboarding = { skipOnboardingTask: vi.fn(() => of({})), approveOnboardingTask: vi.fn(() => of({})), rejectOnboardingTask: vi.fn(), completeOnboardingTask: vi.fn(), uploadOnboardingTaskFile: vi.fn(), editOnboardingTask: vi.fn(), searchOnboardingPeople: () => of([]) };

  async function setup(card: () => unknown, perms: string[]) {
    api.getExitCase.mockReset().mockImplementation(card);
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(perms),
        { provide: OffboardingService, useValue: api }, { provide: OnboardingService, useValue: onboarding }, { provide: FilesService, useValue: {} }],
    });
    const fixture = TestBed.createComponent(ExitPage);
    fixture.componentRef.setInput('id', 'e1');
    await fixture.whenStable();
    await fixture.whenStable();
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }
  const click = (el: HTMLElement | Document, sel: string) => (el.querySelector(sel) as HTMLButtonElement).click();

  it('кадровик: шапка, п’ять кроків, деталі, звірка з 1С, причина з кодом і підставою, кнопки дій', async () => {
    const { el } = await setup(() => of(exitCard({ canManage: true, canEditPlan: true, canReadReason: true, orgEndDate: '2026-12-28', orgDateDiffers: true })), HR);
    expect(el.querySelector('[data-test="case-title"]')?.textContent).toContain('Тестова Звільнена');
    expect(el.querySelectorAll('[data-test="steps"] .step-card').length).toBe(5);
    expect(el.querySelector('[data-test="details"]')?.textContent).toContain('30.12.2026');
    expect(el.querySelector('[data-test="org-differs"]')?.textContent).toContain('28.12.2026');
    expect(el.querySelector('[data-test="reason-code-view"]')?.textContent).toContain('Кар’єрне зростання');
    expect(el.querySelector('[data-test="reason"]')?.textContent).toContain('ст. 38 КЗпП');
    expect(el.querySelector('[data-test="reason-edit"]')).not.toBeNull();
    expect(el.querySelector('[data-test="case-edit"]')).not.toBeNull();
    expect(el.querySelector('[data-test="case-cancel"]')).not.toBeNull();
    expect(el.querySelector('[data-test="order-ack"]')).not.toBeNull();
    expect(el.querySelector('[data-test="settlement-ack"]')).not.toBeNull();
    expect(el.querySelector('[data-test="case-close"]')).toBeNull(); // закрити можна лише після останнього дня
    expect(el.querySelector('[data-test="plan-chip"]')?.textContent).toContain('0/1');
  });

  it('без облікового запису працівника чи з незнайденим записом картка просить вимкнути доступ вручну', async () => {
    const { el } = await setup(() => of(exitCard({ canManage: true, leaverUserId: null, leaverUserName: null, accountIssue: 'user_not_found' })), HR);
    expect(el.querySelector('[data-test="account-missing"]')?.textContent).toContain('вимкніть доступ вручну');
    expect(el.querySelector('[data-test="account-issue"]')?.textContent).toContain('не знайдено');
  });

  it('керівник: категорія видима, код причини й коментар — ні; може підтвердити, але не оформлює наказ', async () => {
    const { el } = await setup(() => of(exitCard({ canApprove: true, canEditPlan: true, canReadReason: false, reasonCode: null, legalBasis: null, reasonComment: null })), MANAGER);
    expect(el.querySelector('[data-test="reason"]')?.textContent).toContain('За власним бажанням');
    expect(el.querySelector('[data-test="reason-code-view"]')).toBeNull();
    expect(el.querySelector('[data-test="reason-hidden"]')).not.toBeNull();
    expect(el.querySelector('[data-test="reason-edit"]')).toBeNull();
    expect(el.querySelector('[data-test="confirm-open"]')).not.toBeNull();
    expect(el.querySelector('[data-test="order-ack"]')).toBeNull();
    expect(el.querySelector('[data-test="case-edit"]')).toBeNull();
    expect(el.querySelector('[data-test="case-cancel"]')).toBeNull();
    expect(el.querySelector('[data-test="interview-hidden"]')).not.toBeNull();
  });

  it('підтвердження керівника: рекомендація обов’язкова, при «ні» — коментар; викликає API й оновлює картку', async () => {
    api.confirmExitByManager.mockReset().mockReturnValue(of(exitCard({ canApprove: true, managerConfirmedAt: '2026-12-11T08:00:00Z', rehire: 'no', rehireComment: 'Причина відмови' })));
    const { fixture, el } = await setup(() => of(exitCard({ canApprove: true })), MANAGER);
    click(el, '[data-test="confirm-open"]');
    await fixture.whenStable();
    click(document, '[data-test="confirm-submit"]');
    await fixture.whenStable();
    expect(api.confirmExitByManager).not.toHaveBeenCalled();
    click(document, '[data-test="rehire-no"]');
    await fixture.whenStable();
    click(document, '[data-test="confirm-submit"]');
    await fixture.whenStable();
    expect(api.confirmExitByManager).not.toHaveBeenCalled(); // «ні» без коментаря
    const c = document.querySelector('[data-test="confirm-comment"]') as HTMLTextAreaElement;
    c.value = 'Причина відмови'; c.dispatchEvent(new Event('input'));
    click(document, '[data-test="confirm-submit"]');
    await fixture.whenStable();
    expect(api.confirmExitByManager).toHaveBeenCalledWith({ id: 'e1', body: { rehire: 'no', comment: 'Причина відмови' } });
    expect(el.querySelector('[data-test="rehire-view"]')?.textContent).toContain('Повторний найм: ні');
    expect(el.querySelector('[data-test="confirm-open"]')?.textContent).toContain('Змінити підтвердження');
  });

  it('«Наказ оформлено» заблоковано без категорії; з категорією — підтвердження й виклик', async () => {
    api.ackExitOrder.mockReset().mockReturnValue(of(exitCard({ canManage: true, orderAckAt: '2026-12-11T08:00:00Z' })));
    const first = await setup(() => of(exitCard({ canManage: true, reasonCategory: null, canReadReason: true })), HR);
    expect((first.el.querySelector('[data-test="order-ack"]') as HTMLButtonElement).disabled).toBe(true);
    expect(first.el.querySelector('[data-test="act-order"]')?.textContent).toContain('Спершу вкажіть категорію');
    TestBed.resetTestingModule();
    const { fixture, el } = await setup(() => of(exitCard({ canManage: true, canReadReason: true })), HR);
    click(el, '[data-test="order-ack"]');
    await fixture.whenStable();
    click(document, '[data-test="reason-confirm"]');
    await fixture.whenStable();
    expect(api.ackExitOrder).toHaveBeenCalledWith({ id: 'e1', body: { fileId: null } });
    expect(el.querySelector('[data-test="act-order"]')?.textContent).toContain('Позначено');
    expect(el.querySelector('[data-test="order-ack"]')).toBeNull();
  });

  it('після останнього дня: «Закрити справу» з підказкою про відкриті пункти; скасування — лише до останнього дня', async () => {
    api.closeExitCase.mockReset().mockReturnValue(of(exitCard({ status: 'closed', canManage: true, closedAt: '2026-12-31T08:00:00Z' })));
    const { fixture, el } = await setup(() => of(exitCard({ status: 'separated', canManage: true, tasksDone: 3, tasksTotal: 4, accountDeactivatedAt: '2026-12-31T00:15:00Z' })), HR);
    expect(el.querySelector('[data-test="case-cancel"]')).toBeNull();
    expect(el.querySelector('[data-test="close-hint"]')?.textContent).toContain('1');
    expect(el.querySelector('[data-test="account-off"]')).not.toBeNull();
    click(el, '[data-test="case-close"]');
    await fixture.whenStable();
    click(document, '[data-test="reason-confirm"]');
    await fixture.whenStable();
    expect(api.closeExitCase).toHaveBeenCalledWith({ id: 'e1' });
    expect(el.querySelector('[data-test="case-status"]')?.textContent).toContain('Закрито');
    expect(el.querySelector('[data-test="case-close"]')).toBeNull();
  });

  it('керівник, який не встиг до наказу, може вказати «повторний найм» і після нього; кадровика попереджаємо перед закриттям', async () => {
    const late = { status: 'separated', orderAckAt: '2026-12-11T08:00:00Z' };
    const manager = await setup(() => of(exitCard({ ...late, canApprove: true })), MANAGER);
    expect(manager.el.querySelector('[data-test="confirm-open"]')).not.toBeNull();
    TestBed.resetTestingModule();
    const done = await setup(() => of(exitCard({ ...late, canApprove: true, managerConfirmedAt: '2026-12-10T08:00:00Z', rehire: 'yes' })), MANAGER);
    expect(done.el.querySelector('[data-test="confirm-open"]')).toBeNull();
    TestBed.resetTestingModule();
    const hr = await setup(() => of(exitCard({ ...late, canManage: true })), HR);
    click(hr.el, '[data-test="case-close"]');
    await hr.fixture.whenStable();
    expect(document.body.textContent).toContain('Керівник ще не вказав');
  });

  it('обхідний лист за фазами: виконавець, «Виконано» лише там, де закриває кадровик, «Не потрібно» викликає спільний ендпоінт', async () => {
    const tasks = [
      exitTask({ id: 'a', title: 'Видати копію наказу', category: 'hr_document', assigneeRole: 'hr_admin' }),
      exitTask({ id: 'b', title: 'Вимкнути обліковий запис', category: 'access_revoke', assigneeRole: 'it_admin' }),
      exitTask({ id: 'c', title: 'Передати справи', phase: 'before_last_day', category: 'handover', assigneeKind: 'leaver', assigneeRole: null }),
    ];
    const { fixture, el } = await setup(() => of(exitCard({ canManage: true, canEditPlan: true, tasks, tasksTotal: 3 })), HR);
    expect(el.querySelector('[data-test="group-before_last_day"]')?.textContent).toContain('Передати справи');
    expect(el.querySelector('[data-test="group-last_day"]')?.textContent).toContain('Вимкнути обліковий запис');
    const hrTask = el.querySelector('[data-test="task-hr_document"]') as HTMLElement;
    expect(hrTask.querySelector('[data-test="task-complete"]')).not.toBeNull();
    expect((el.querySelector('[data-test="task-access_revoke"]') as HTMLElement).querySelector('[data-test="task-complete"]')).toBeNull(); // ІТ закриває з «Моїх задач»
    expect((el.querySelector('[data-test="task-handover"]') as HTMLElement).textContent).toContain('Працівник, що звільняється');
    click(hrTask, '[data-test="task-skip"]');
    await fixture.whenStable();
    click(document, '[data-test="reason-confirm"]');
    await fixture.whenStable();
    expect(onboarding.skipOnboardingTask).toHaveBeenCalledWith({ id: 'a' });
    expect(el.querySelector('[data-test="task-add"]')).not.toBeNull();
  });

  it('історія й помилка 404: справа поза областю — порожній стан', async () => {
    const hist = await setup(() => of(exitCard({ canManage: true })), HR);
    click(hist.el, '[data-test="tab-history"]');
    await hist.fixture.whenStable();
    expect(hist.el.querySelector('[data-test="history"]')?.textContent).toContain('Справу створено');
    TestBed.resetTestingModule();
    const nf = await setup(() => throwError(() => new HttpErrorResponse({ status: 404 })), HR);
    expect(nf.el.textContent).toContain('Справу не знайдено');
  });

  it('HRBP: бачить і розкриває відповіді (запит одного перегляду), вносить відповіді працівника; керівник не бачить блоку відповідей', async () => {
    api.getExitInterviews.mockReset().mockReturnValue(of({ interviews: [{
      id: 'i1', formCode: 'exit-leaver', formVersion: 1, respondent: 'leaver', mode: 'self', declined: false, authorUserId: 'u-l', authorName: 'Тестова Звільнена',
      enteredByUserId: null, answers: { main_reason: 'career_growth', pay: 2, recommend: false }, comment: 'Вільний коментар', submittedAt: '2026-12-20T08:00:00Z', purged: false,
    }] }));
    api.getExitForm.mockReset().mockReturnValue(of({
      code: 'exit-leaver', version: 1, title: 'Анкета працівника', respondent: 'leaver', questions: [
        { key: 'main_reason', text: 'Головна причина звільнення', type: 'reason', required: true }, { key: 'pay', text: 'Оплата праці', type: 'scale5', required: true },
        { key: 'recommend', text: 'Чи порекомендували б', type: 'yes_no', required: true }],
    }));
    const hrbp = ['offboarding.case.read', 'offboarding.reason.read', 'offboarding.interview.read', 'offboarding.interview.respond'];
    const { fixture, el } = await setup(() => of(exitCard({ canReadInterview: true, canReadReason: true, interviews: interviews([{ submitted: true, mode: 'self', submittedAt: '2026-12-20T08:00:00Z' }]) })), hrbp);
    expect(el.querySelector('[data-test="interview-hidden"]')).toBeNull();
    expect(el.querySelector('[data-test="interview-exit-leaver"]')?.textContent).toContain('заповнено');
    expect(el.querySelector('[data-test="answers-exit-leaver"]')).toBeNull(); // без явного кроку відповіді не запитуються
    expect(api.getExitInterviews).not.toHaveBeenCalled();
    click(el, '[data-test="interview-show"]');
    await fixture.whenStable();
    await fixture.whenStable();
    expect(api.getExitInterviews).toHaveBeenCalledTimes(1);
    const shown = el.querySelector('[data-test="answers-exit-leaver"]')?.textContent ?? '';
    expect(shown).toContain('Оплата праці');
    expect(shown).toContain('2 / 5');
    expect(shown).toContain('Кар’єрне зростання'); // назва причини з довідника, а не код
    expect(shown).not.toContain('career_growth');
    expect(shown).toContain('Вільний коментар');
    expect(el.querySelector('[data-test="decline-leaver"]')).toBeNull(); // анкету вже подано
    expect(el.querySelector('[data-test="fill-manager"]')).toBeNull(); // не керівник
  });

  it('HRBP вносить анкету працівника зі слів і позначає відмову', async () => {
    api.submitExitInterview.mockReset().mockReturnValue(of(interviews()));
    api.getExitForm.mockReset().mockReturnValue(of({
      code: 'exit-leaver', version: 1, title: 'Анкета працівника', respondent: 'leaver', questions: [{ key: 'pay', text: 'Оплата праці', type: 'scale5', required: true }],
    }));
    const hrbp = ['offboarding.case.read', 'offboarding.interview.read', 'offboarding.interview.respond'];
    const { fixture, el } = await setup(() => of(exitCard({ canReadInterview: true })), hrbp);
    click(el, '[data-test="decline-leaver"]');
    await fixture.whenStable();
    click(document, '[data-test="reason-confirm"]');
    await fixture.whenStable();
    expect(api.submitExitInterview).toHaveBeenLastCalledWith({ id: 'e1', body: { formCode: 'exit-leaver', mode: 'conversation', declined: true, answers: {}, comment: null } });

    click(el, '[data-test="fill-leaver"]');
    await fixture.whenStable();
    await fixture.whenStable();
    click(document, '[data-test="interview-submit"]');
    await fixture.whenStable();
    expect(api.submitExitInterview).toHaveBeenCalledTimes(1); // обов'язкова шкала не заповнена
    const mode = document.querySelector('[data-test="interview-mode"]') as HTMLSelectElement;
    mode.value = 'paper'; mode.dispatchEvent(new Event('change'));
    (document.querySelector('[data-test="q-pay"] input[type="radio"][value="4"]') ?? document.querySelectorAll('[data-test="q-pay"] input')[3]).dispatchEvent(new Event('change'));
    await fixture.whenStable();
    click(document, '[data-test="interview-submit"]');
    await fixture.whenStable();
    expect(api.submitExitInterview).toHaveBeenLastCalledWith({ id: 'e1', body: { formCode: 'exit-leaver', answers: { pay: 4 }, comment: null, mode: 'paper', declined: false } });
  });

  it('керівник заповнює свою анкету без вибору способу', async () => {
    api.submitExitInterview.mockReset().mockReturnValue(of(interviews([{}, { submitted: true, mode: 'self' }])));
    api.getExitForm.mockReset().mockReturnValue(of({
      code: 'exit-manager', version: 1, title: 'Анкета керівника', respondent: 'manager', questions: [{ key: 'expected', text: 'Чи очікувано', type: 'yes_no', required: true }],
    }));
    const { fixture, el } = await setup(() => of(exitCard({ canApprove: true, canEditPlan: true })), MANAGER);
    expect(el.querySelector('[data-test="fill-leaver"]')).toBeNull();
    click(el, '[data-test="fill-manager"]');
    await fixture.whenStable();
    await fixture.whenStable();
    expect(document.querySelector('[data-test="interview-mode"]')).toBeNull();
    (document.querySelectorAll('[data-test="q-expected"] input')[0] as HTMLInputElement).dispatchEvent(new Event('change'));
    await fixture.whenStable();
    click(document, '[data-test="interview-submit"]');
    await fixture.whenStable();
    expect(api.submitExitInterview).toHaveBeenCalledWith({ id: 'e1', body: { formCode: 'exit-manager', answers: { expected: true }, comment: null, mode: null, declined: false } });
  });

  it('розрахунок підтверджують із датою й номером відомості', async () => {
    const { fixture, el } = await setup(() => of(exitCard({ status: 'separated', canManage: true })), HR);
    api.ackExitSettlement.mockReset().mockReturnValue(of(exitCard({ status: 'separated', canManage: true, settlementAckAt: '2026-12-31T08:00:00Z', settlementAckByName: 'Кадровик Тест', settledOn: '2026-12-30', settlementRef: 'В-7' })));
    click(el, '[data-test="settlement-ack"]');
    await fixture.whenStable();
    const date = document.querySelector('[data-test="ack-settled-on"] input') as HTMLInputElement;
    date.value = '2026-12-30'; date.dispatchEvent(new Event('input'));
    const ref = document.querySelector('[data-test="ack-reference"]') as HTMLInputElement;
    ref.value = ' В-7 '; ref.dispatchEvent(new Event('input'));
    click(document, '[data-test="ack-confirm"]');
    await fixture.whenStable();
    expect(api.ackExitSettlement).toHaveBeenCalledWith({ id: 'e1', body: { fileId: null, settledOn: '2026-12-30', reference: 'В-7' } });
    const text = el.querySelector('[data-test="act-settlement"]')?.textContent;
    expect(text).toContain('Кадровик Тест');
    expect(text).toContain('В-7');
    expect(text).toContain('без звірки з 1С');
  });

  it('особова справа: до останнього дня й без документів передати не можна, у закритій справі — можна', async () => {
    const before = await setup(() => of(exitCard({ canManage: true })), HR);
    expect(before.el.querySelector('[data-test="archive-ack"]')).toBeNull();
    TestBed.resetTestingModule();
    const missing = await setup(() => of(exitCard({ status: 'separated', canManage: true, documentsMissing: 2 })), HR);
    expect((missing.el.querySelector('[data-test="archive-ack"]') as HTMLButtonElement).disabled).toBe(true);
    expect(missing.el.querySelector('[data-test="act-archive"]')?.textContent).toContain('Бракує документів: 2');
    TestBed.resetTestingModule();
    api.ackExitArchive.mockReset().mockReturnValue(of(exitCard({ status: 'closed', canManage: true, archiveAckAt: '2026-12-31T08:00:00Z', archiveRef: 'ОС-15' })));
    const closed = await setup(() => of(exitCard({ status: 'closed', canManage: true, documentsMissing: 0 })), HR);
    click(closed.el, '[data-test="archive-ack"]');
    await closed.fixture.whenStable();
    click(document, '[data-test="ack-confirm"]');
    await closed.fixture.whenStable();
    expect(api.ackExitArchive).toHaveBeenCalledWith({ id: 'e1', body: { reference: null } });
    expect(closed.el.querySelector('[data-test="act-archive"]')?.textContent).toContain('ОС-15');
  });

  it('виконаний пункт без документа: позначка й «Додати документ» лише кадровику', async () => {
    const tasks = [exitTask({ status: 'done', documentRequired: true, documentMissing: true })];
    const hr = await setup(() => of(exitCard({ status: 'closed', canManage: true, tasks })), HR);
    expect(hr.el.querySelector('[data-test="task-document-missing"]')).not.toBeNull();
    expect(hr.el.querySelector('[data-test="task-document-add"]')).not.toBeNull();
    TestBed.resetTestingModule();
    const manager = await setup(() => of(exitCard({ status: 'closed', tasks })), MANAGER);
    expect(manager.el.querySelector('[data-test="task-document-missing"]')).not.toBeNull();
    expect(manager.el.querySelector('[data-test="task-document-add"]')).toBeNull();
  });

  it('«Нагадати виконавцям»: після підтвердження — один запит із ключем повтору; керівникові кнопки немає', async () => {
    api.remindExitAssignees.mockReset().mockReturnValue(of({ assigneesReminded: 1, recipients: 2, tasksReminded: 1, skippedNoRecipient: 0, skippedNotOpen: 0, assignees: [], nextAllowedAt: '', reminderId: 'r', sentAt: '' }));
    const { fixture, el } = await setup(() => of(exitCard({ canManage: true })), HR);
    click(el, '[data-test="remind"]');
    await fixture.whenStable();
    expect(api.remindExitAssignees).not.toHaveBeenCalled();
    click(document, '[data-test="reason-confirm"]');
    await fixture.whenStable();
    expect(api.remindExitAssignees).toHaveBeenCalledExactlyOnceWith({ id: 'e1', 'Idempotency-Key': expect.any(String), body: { taskIds: null } });
    TestBed.resetTestingModule();
    const m = await setup(() => of(exitCard({ canApprove: true })), MANAGER);
    expect(m.el.querySelector('[data-test="remind"]')).toBeNull();
  });
});
