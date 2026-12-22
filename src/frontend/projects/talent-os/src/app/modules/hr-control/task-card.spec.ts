import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { HrControlService, MilitaryService } from 'api';
import { of, throwError } from 'rxjs';
import { taskCard, taskItem } from '../../../testing/control-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { ControlTaskCard } from './task-card';

describe('ControlTaskCard', () => {
  function setup(card = taskCard(), hrApi: Record<string, unknown> = {}, milApi: Record<string, unknown> = {}, military = false) {
    const hr = {
      getHrControlTask: vi.fn(() => of(card)), claimHrControlTask: vi.fn(() => of(taskCard({ task: taskItem({ assigneeUserId: 'u1', assigneeName: 'Кадровик', mine: true }) }))),
      resolveHrControlTask: vi.fn(() => of(taskCard({ task: taskItem({ status: 'done', resolution: 'extended' }) }))), dismissHrControlTask: vi.fn(() => of(card)),
      reopenHrControlTask: vi.fn(() => of(card)), ...hrApi,
    };
    const mil = {
      getMilitaryTask: vi.fn(() => of(card)), stageMilitaryTask: vi.fn(() => of(card)), claimMilitaryTask: vi.fn(() => of(card)),
      resolveMilitaryTask: vi.fn(() => of(card)), reopenMilitaryTask: vi.fn(() => of(card)), ...milApi,
    };
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestI18n(), provideFakeAuth([]), { provide: HrControlService, useValue: hr }, { provide: MilitaryService, useValue: mil }],
    });
    const fixture = TestBed.createComponent(ControlTaskCard);
    fixture.componentRef.setInput('id', 't1');
    fixture.componentRef.setInput('military', military);
    return { fixture, hr, mil, el: fixture.nativeElement as HTMLElement };
  }
  const click = (el: HTMLElement, test: string) => (el.querySelector(`[data-test="${test}"]`) as HTMLElement).click();

  it('показує суб\'єкта, знахідку, кроки й історію; кнопки лише за actions', async () => {
    const { fixture, el } = setup();
    await fixture.whenStable();
    expect(el.querySelector('[data-test="task-title"]')?.textContent).toContain('строковий договір');
    expect(el.querySelector('[data-test="task-details"]')?.textContent).toContain('Агроном');
    expect(el.querySelector('[data-test="task-finding"]')?.textContent).toContain('17.12.2026');
    expect(el.querySelector('[data-test="task-steps"]')?.textContent).toContain('надіслано');
    expect(el.querySelector('[data-test="task-history"]')?.textContent).toContain('Задачу створено');
    expect(el.querySelector('[data-test="act-claim"]')).not.toBeNull();
    expect(el.querySelector('[data-test="act-resolve"]')).not.toBeNull();
    expect(el.querySelector('[data-test="act-dismiss"]')).toBeNull();
    expect(el.querySelector('[data-test="act-reopen"]')).toBeNull();
  });

  it('«Взяти в роботу» передає версію картки й оновлює її', async () => {
    const { fixture, hr, el } = setup();
    await fixture.whenStable();
    click(el, 'act-claim');
    await fixture.whenStable();
    expect(hr.claimHrControlTask).toHaveBeenCalledWith({ id: 't1', body: { version: 5 } });
    expect(el.querySelector('[data-test="act-claim"]')).toBeNull();
  });

  it('«Опрацьовано»: діалог з резолюціями сервера; без вибору не надсилає, з вибором і приміткою надсилає', async () => {
    const { fixture, hr, el } = setup();
    await fixture.whenStable();
    click(el, 'act-resolve');
    await fixture.whenStable();
    const options = Array.from(el.querySelectorAll('[data-test="dialog-code"] option')).map((o) => o.textContent?.trim());
    expect(options).toEqual(['Оберіть', 'Продовжено', 'Строк завершено', 'Інше']);
    click(el, 'dialog-confirm');
    expect(hr.resolveHrControlTask).not.toHaveBeenCalled();
    const select = el.querySelector('[data-test="dialog-code"]') as HTMLSelectElement;
    select.value = 'extended';
    select.dispatchEvent(new Event('change'));
    const note = el.querySelector('[data-test="dialog-note"]') as HTMLTextAreaElement;
    note.value = 'до 2027';
    note.dispatchEvent(new Event('input'));
    click(el, 'dialog-confirm');
    await fixture.whenStable();
    expect(hr.resolveHrControlTask).toHaveBeenCalledWith({ id: 't1', body: { resolution: 'extended', note: 'до 2027', version: 5 } });
    expect(el.querySelector('[data-test="task-status"]')?.textContent).toContain('Опрацьована');
  });

  it('помилка даних: «Не помилка» з причиною; закрита задача: «Відкрити знову»', async () => {
    const open = taskCard({ actions: { canClaim: true, canResolve: true, canDismiss: true, canReopen: false, canStage: false, resolutions: ['fixed_in_1c'], dismissReasons: ['correct_in_1c', 'other'] } });
    const { fixture, hr, el } = setup(open);
    await fixture.whenStable();
    click(el, 'act-dismiss');
    await fixture.whenStable();
    const select = el.querySelector('[data-test="dialog-code"]') as HTMLSelectElement;
    select.value = 'correct_in_1c';
    select.dispatchEvent(new Event('change'));
    click(el, 'dialog-confirm');
    await fixture.whenStable();
    expect(hr.dismissHrControlTask).toHaveBeenCalledWith({ id: 't1', body: { reason: 'correct_in_1c', note: null, version: 5 } });

    TestBed.resetTestingModule();
    const closed = setup(taskCard({ task: taskItem({ status: 'done' }), actions: { canClaim: false, canResolve: false, canDismiss: false, canReopen: true, canStage: false, resolutions: [], dismissReasons: [] } }));
    await closed.fixture.whenStable();
    click(closed.el, 'act-reopen');
    await closed.fixture.whenStable();
    expect(closed.hr.reopenHrControlTask).toHaveBeenCalledWith({ id: 't1', body: { version: 5 } });
  });

  it('військова задача: окремий API, етапи подання, «документи зібрано»', async () => {
    const card = taskCard({
      task: taskItem({ area: 'military', kind: 'military.reservation', kindName: 'Строк бронювання', stage: 'task' }),
      actions: { canClaim: false, canResolve: true, canDismiss: false, canReopen: false, canStage: true, resolutions: ['extended', 'ended', 'other'], dismissReasons: [] },
    });
    const { fixture, hr, mil, el } = setup(card, {}, {}, true);
    await fixture.whenStable();
    expect(mil.getMilitaryTask).toHaveBeenCalledWith({ id: 't1' }, expect.anything());
    expect(hr.getHrControlTask).not.toHaveBeenCalled();
    expect(el.querySelector('[data-test="act-stage-task"]')).toBeNull();
    click(el, 'act-stage-documents');
    await fixture.whenStable();
    expect(mil.stageMilitaryTask).toHaveBeenCalledWith({ id: 't1', body: { stage: 'documents', version: 5 } });
  });

  it('історія показує етап словами, а не кодом', async () => {
    const card = taskCard({ history: [{ at: '2026-12-22T10:00:00Z', kind: 'staged', code: 'documents', actorUserId: null, actorName: 'Кадровик Вигаданий' }] });
    const { fixture, el } = setup(card, {}, {}, true);
    await fixture.whenStable();
    expect(el.querySelector('[data-test="task-history"]')!.textContent).toContain('Змінено етап: Документи зібрано');
  });

  it('чужа чи вилучена задача (404): повідомлення без даних', async () => {
    const { fixture, el } = setup(taskCard(), { getHrControlTask: vi.fn(() => throwError(() => new HttpErrorResponse({ status: 404 }))) });
    await fixture.whenStable();
    expect(el.querySelector('[data-test="task-not-found"]')).not.toBeNull();
    expect(el.querySelector('[data-test="task-actions"]')).toBeNull();
  });
});
