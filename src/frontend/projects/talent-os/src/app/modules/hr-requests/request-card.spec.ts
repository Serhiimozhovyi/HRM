import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { HrRequestsService, OffboardingService, OrgService } from 'api';
import { of } from 'rxjs';
import { hrCard, noActions } from '../../../testing/hr-request-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { RequestCard } from './request-card';

const comment = (over: object = {}) => ({ id: 'c1', authorUserId: 'h1', authorName: 'Кадровик Тест', kind: 'question', internal: false, body: 'Уточніть дату', createdAt: '2026-12-10T09:00:00Z', ...over });

describe('RequestCard', () => {
  const api = {
    getHrRequest: vi.fn(), claimHrRequest: vi.fn(), decideHrRequest: vi.fn(), completeHrRequest: vi.fn(), cancelHrRequest: vi.fn(), commentHrRequest: vi.fn(),
    submitHrRequest: vi.fn(), copyHrRequest: vi.fn(), deleteHrRequest: vi.fn(), uploadHrRequestFile: vi.fn(), downloadHrRequestFile: vi.fn(),
  };
  const listExitCases = vi.fn();

  function setup(card = hrCard(), perms = ['hradmin.request.read']) {
    for (const f of Object.values(api)) f.mockReset();
    listExitCases.mockReset();
    listExitCases.mockReturnValue(of({ items: [{ id: 'x1' }], nextCursor: null }));
    api.getHrRequest.mockReturnValue(of(card));
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]), provideTestI18n(), provideFakeAuth(perms),
        { provide: HrRequestsService, useValue: api }, { provide: OrgService, useValue: { listDepartments: () => of([]) } },
        { provide: OffboardingService, useValue: { listExitCases } },
      ],
    });
    const fixture = TestBed.createComponent(RequestCard);
    fixture.componentRef.setInput('id', 'r1');
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }
  const click = (el: HTMLElement, sel: string) => (el.querySelector(sel) as HTMLButtonElement).click();

  it('ініціатор: шапка, поля форми (сума «12 345,00 грн»), історія; лише «Скасувати» за прапорцями; без внутрішніх нотаток', async () => {
    const { fixture, el } = setup(hrCard({ actions: { ...noActions, canCancel: true, canComment: true, canCopy: true, canEdit: true }, comments: [comment()] }));
    await fixture.whenStable();
    expect(el.querySelector('[data-test="request-title"]')?.textContent).toContain('HR-000001');
    expect(el.querySelector('[data-test="request-status"]')?.textContent).toContain('На погодженні');
    expect(el.querySelector('[data-test="restricted-chip"]')).not.toBeNull();
    expect((el.querySelector('[data-test="value-newSalary"]')?.textContent ?? '').replace(/\s/g, ' ')).toBe('12 345,00 грн');
    expect(el.querySelector('[data-test="value-effectiveDate"]')?.textContent).toBe('15.12.2026');
    expect(el.querySelectorAll('[data-test="history"] li').length).toBe(1);
    expect(el.querySelector('[data-test="act-cancel"]')).not.toBeNull();
    for (const a of ['act-claim', 'act-approve', 'act-reject', 'act-done']) expect(el.querySelector(`[data-test="${a}"]`)).toBeNull();
    expect(el.querySelector('[data-test="comment-kind"]')).toBeNull(); // ініціатор лише відповідає
    expect(el.querySelector('[data-test="comment"]')?.textContent).toContain('Питання HR');
  });

  it('кадровик: внутрішні нотатки помічені, вибір «внутрішня нотатка»; «Взяти в роботу» → картка оновлюється', async () => {
    const { fixture, el } = setup(
      hrCard({ actions: { ...noActions, canClaim: true, canComment: true, canCommentInternal: true }, comments: [comment({ id: 'c2', kind: 'note', internal: true, body: 'Лише для HR' })] }),
      ['hradmin.request.read', 'hradmin.request.handle'],
    );
    api.claimHrRequest.mockReturnValue(of(hrCard({ handlerName: 'Кадровик Тест', actions: { ...noActions, canDecide: true } })));
    await fixture.whenStable();
    expect(el.querySelector('[data-test="comment"].internal')?.textContent).toContain('Внутрішня нотатка (лише HR)');
    click(el, '[data-test="act-claim"]');
    await fixture.whenStable();
    expect(api.claimHrRequest).toHaveBeenCalledWith({ id: 'r1' }, expect.anything());
    expect(el.querySelector('[data-test="act-claim"]')).toBeNull();
    expect(el.querySelector('[data-test="act-approve"]')).not.toBeNull();
  });

  it('рішення: відхилення без коментаря не йде, з коментарем — йде; погодження — без обов\'язкового коментаря', async () => {
    const { fixture, el } = setup(hrCard({ actions: { ...noActions, canDecide: true } }), ['hradmin.request.read', 'hradmin.request.decide-pay']);
    api.decideHrRequest.mockReturnValue(of(hrCard({ status: 'rejected', outcome: 'rejected', decidedAt: '2026-12-11T09:00:00Z', decidedByName: 'Кадровик Тест', decisionComment: 'Немає бюджету' })));
    await fixture.whenStable();
    click(el, '[data-test="act-reject"]');
    fixture.detectChanges();
    click(el, '[data-test="dialog-confirm"]');
    fixture.detectChanges();
    expect(api.decideHrRequest).not.toHaveBeenCalled();
    const text = el.querySelector('[data-test="dialog-text"]') as HTMLTextAreaElement;
    text.value = 'Немає бюджету';
    text.dispatchEvent(new Event('input'));
    click(el, '[data-test="dialog-confirm"]');
    await fixture.whenStable();
    expect(api.decideHrRequest).toHaveBeenCalledWith({ id: 'r1', body: { approve: false, comment: 'Немає бюджету' } }, expect.anything());
    expect(el.querySelector('[data-test="decision-comment"]')?.textContent).toContain('Немає бюджету');
    expect(el.querySelector('[data-test="request-status"]')?.textContent).toContain('Відхилено');
  });

  it('переведення без вільної ставки: попередження видно до рішення', async () => {
    const { fixture, el } = setup(hrCard({ warnings: ['staffing_unit_occupied'], actions: { ...noActions, canDecide: true } }));
    await fixture.whenStable();
    expect(el.querySelector('[data-test="warning-staffing_unit_occupied"]')?.textContent).toContain('немає вільної ставки');
    expect(el.querySelector('[data-test="act-approve"]')).not.toBeNull();
  });

  it('BPMS: показано крок процесу, кнопок рішення немає; звільнення: посилання на справу звільнення', async () => {
    const bpms = setup(hrCard({ process: { runId: 'r', engine: 'bpms', status: 'step-2', assigneeName: null, assigneeUserId: null, claimedAt: null, engineChanged: false } }));
    await bpms.fixture.whenStable();
    expect(bpms.el.querySelector('[data-test="bpms-note"]')?.textContent).toContain('step-2');
    expect(bpms.el.querySelector('[data-test="act-approve"]')).toBeNull();
    TestBed.resetTestingModule();

    const { fixture, el } = setup(hrCard({ typeCode: 'dismissal', status: 'done' }), ['hradmin.request.read', 'offboarding.case.read']);
    await fixture.whenStable();
    expect(listExitCases).toHaveBeenCalledWith({ requestId: 'r1', limit: 1 }, expect.anything());
    expect(el.querySelector('[data-test="to-exit-case"]')?.getAttribute('href')).toBe('/offboarding/x1');
    expect(el.querySelector('[data-test="dismissal-hint"]')).toBeNull();
  });

  it('звільнення погоджено, справи ще немає: пояснення замість порожнечі', async () => {
    const { fixture, el } = setup(hrCard({ typeCode: 'dismissal', status: 'done' }), ['hradmin.request.read', 'offboarding.case.read']);
    listExitCases.mockReturnValue(of({ items: [], nextCursor: null }));
    await fixture.whenStable();
    expect(el.querySelector('[data-test="to-exit-case"]')).toBeNull();
    expect(el.querySelector('[data-test="dismissal-hint"]')).not.toBeNull();
    fixture.destroy();
  });

  it('коментар кадровика: нотатка йде як internal; «Виконано» передає файли виконання', async () => {
    const approved = hrCard({
      status: 'approved', actions: { ...noActions, canComment: true, canCommentInternal: true, canDone: true },
      files: [{ fileId: 'f1', name: 'Наказ.pdf', kind: 'fulfilment', size: 2048, addedAt: '2026-12-11T09:00:00Z' }],
    });
    const { fixture, el } = setup(approved, ['hradmin.request.read', 'hradmin.request.handle']);
    api.commentHrRequest.mockReturnValue(of(approved));
    api.completeHrRequest.mockReturnValue(of(hrCard({ status: 'done', doneAt: '2026-12-12T09:00:00Z', doneNote: 'Наказ 1' })));
    await fixture.whenStable();
    const sel = el.querySelector('[data-test="comment-kind"]') as HTMLSelectElement;
    sel.value = 'note';
    sel.dispatchEvent(new Event('change'));
    const t = el.querySelector('[data-test="comment-text"]') as HTMLTextAreaElement;
    t.value = 'Перевірити бюджет';
    t.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    click(el, '[data-test="comment-send"]');
    await fixture.whenStable();
    expect(api.commentHrRequest).toHaveBeenCalledWith({ id: 'r1', body: { kind: 'note', body: 'Перевірити бюджет', internal: true } });

    click(el, '[data-test="act-done"]');
    fixture.detectChanges();
    const note = el.querySelector('[data-test="dialog-text"]') as HTMLTextAreaElement;
    note.value = 'Наказ 1';
    note.dispatchEvent(new Event('input'));
    click(el, '[data-test="dialog-confirm"]');
    await fixture.whenStable();
    expect(api.completeHrRequest).toHaveBeenCalledWith({ id: 'r1', body: { note: 'Наказ 1', fileIds: ['f1'] } }, expect.anything());
    expect(el.querySelector('[data-test="done-note"]')?.textContent).toContain('Наказ 1');
  });

  it('наставник показаний іменем з API; файл завантажується через згенерований сервіс', async () => {
    const { fixture, el } = setup(hrCard({
      typeCode: 'mentor', visibility: 'scope', form: { mentorPersonId: 'p9', goal: 'Вигадана мета' }, personNames: { mentorPersonId: 'Наставник Вигаданий' },
      files: [{ fileId: 'f1', name: 'План.pdf', kind: 'attachment', size: 2048, addedAt: '2026-12-11T09:00:00Z' }],
    }));
    api.downloadHrRequestFile.mockReturnValue(of(new Blob(['x'])));
    const createUrl = vi.fn(() => 'blob:x');
    const revokeUrl = vi.fn();
    Object.assign(URL, { createObjectURL: createUrl, revokeObjectURL: revokeUrl });
    await fixture.whenStable();
    expect(el.querySelector('[data-test="value-mentorPersonId"]')?.textContent).toBe('Наставник Вигаданий');
    click(el, '[data-test="file-link"]');
    expect(api.downloadHrRequestFile).toHaveBeenCalledWith({ id: 'r1', fileId: 'f1' });
    expect(createUrl).toHaveBeenCalled();
    expect(revokeUrl).toHaveBeenCalledWith('blob:x');
  });

  it('чужий запит (404): повідомлення «Запит не знайдено»', async () => {
    const { fixture, el } = setup();
    const { HttpErrorResponse } = await import('@angular/common/http');
    const { throwError } = await import('rxjs');
    api.getHrRequest.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    fixture.componentInstance.ngOnInit();
    await fixture.whenStable();
    expect(el.querySelector('[data-test="request-not-found"]')).not.toBeNull();
  });
});
