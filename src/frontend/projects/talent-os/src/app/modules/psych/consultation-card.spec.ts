import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, provideRouter } from '@angular/router';
import { PsychologyService } from 'api';
import { UiToastService } from 'ui';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { ConsultationCard } from './consultation-card';

const client = { id: 'cl1', fullName: 'Тестовий Клієнт', enterprise: 'Тест-підприємство', department: 'Відділ А', position: 'Посада Б', category: 'employee', enterpriseId: 'e1', source: '1c' };
const card = (over: Record<string, unknown> = {}) => ({
  consultation: { id: 'c1', bookingId: 'b1', client, staffId: 's1', staffName: 'Тестова Спеціалістка', format: 'online', visitType: 'primary', category: 'employee',
    topicCode: null, topicCodes: [], veteranStage: null, durationMin: 50, status: 'draft', heldOn: '2026-12-15', startsAt: '2026-12-15T08:00:00Z', hasNotes: true, isMine: true, version: 7, ...over },
  viewers: ['Тестова Спеціалістка'],
});

describe('ConsultationCard', () => {
  const getNotes = vi.fn(() => of({ notes: 'Тестова нотатка', request: 'Тестовий опис' }));
  const setNotes = vi.fn(() => of(undefined));
  const finalize = vi.fn(() => of(card({ status: 'final' }).consultation));
  const update = vi.fn(() => of(card().consultation));

  async function setup(over: Record<string, unknown> = {}, perms: string[] = ['psych.workspace']) {
    [getNotes, setNotes, finalize, update].forEach((m) => m.mockClear());
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), provideFakeAuth(perms), provideRouter([]),
        { provide: UiToastService, useValue: { success: vi.fn(), error: vi.fn() } },
        { provide: ActivatedRoute, useValue: { snapshot: { paramMap: { get: () => 'c1' } } } },
        { provide: PsychologyService, useValue: {
          getPsychConsultation: () => (over['__error'] ? throwError(() => over['__error']) : of(card(over))), listPsychTopics: () => of([1, 2, 3, 4, 5, 6].map((n) => ({ code: `t${n}`, title: `Тестова тематика ${n}`, active: true })).concat({ code: 'old', title: 'Стара тематика', active: false })),
          listPsychAccessLog: () => of([{ id: 'l1', action: 'view', staffKind: 'psychologist', reason: null, occurredAt: '2026-12-15T08:00:00Z', entityIds: ['c1'], entityType: 'consultation', userId: 'u1' }]),
          readPsychConsultationNotes: getNotes, setPsychConsultationNotes: setNotes, finalizePsychConsultation: finalize, updatePsychConsultation: update } }],
    });
    const fixture = TestBed.createComponent(ConsultationCard);
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    const click = async (sel: string) => { (el.querySelector(sel) as HTMLElement).click(); fixture.detectChanges(); await fixture.whenStable(); };
    return { fixture, el, click };
  }

  it('показує дані з Org з позначкою 1С, «Хто бачить» і журнал; нотатки не завантажені, поки не натиснути кнопку', async () => {
    const { el } = await setup();
    expect(el.querySelector('[data-test="client-data"]')?.textContent).toContain('Тест-підприємство');
    expect(el.querySelector('[data-test="source-1c"]')).not.toBeNull();
    expect(el.querySelector('[data-test="viewers"]')?.textContent).toContain('Тестова Спеціалістка');
    expect(el.querySelectorAll('[data-test="log-row"]').length).toBe(1);
    expect(el.querySelector('[data-test="notes"]')).toBeNull();
    expect(getNotes).not.toHaveBeenCalled();
  });

  it('«Показати нотатки» вантажить нотатки окремим запитом; збереження не передає версію картки', async () => {
    const { el, click, fixture } = await setup();
    await click('[data-test="show-notes"]');
    expect(getNotes).toHaveBeenCalledWith({ id: 'c1', body: { reason: null } });
    const area = el.querySelector('[data-test="notes"]') as HTMLTextAreaElement;
    expect(area.value).toBe('Тестова нотатка');
    expect(el.querySelector('[data-test="request-text"]')?.textContent).toContain('Тестовий опис');
    area.value = 'Тестова нотатка 2'; area.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    await click('[data-test="save-notes"]');
    expect(setNotes).toHaveBeenCalledWith({ id: 'c1', body: { notes: 'Тестова нотатка 2', version: null } });
  });

  it('кілька тем: вибір надсилається масивом, після п\'ятої решта недоступна', async () => {
    const { el, click } = await setup({ topicCodes: ['t1'] });
    const box = (code: string) => el.querySelector(`[data-test="topic-${code}"]`) as HTMLInputElement;
    expect(box('t1').checked).toBe(true);
    expect(box('old')).toBeNull();
    for (const code of ['t2', 't3', 't4', 't5']) await click(`[data-test="topic-${code}"]`);
    expect(box('t6').disabled).toBe(true);
    expect(box('t5').disabled).toBe(false);
    await click('[data-test="save-meta"]');
    expect(update).toHaveBeenCalledWith({ id: 'c1', body: expect.objectContaining({ topicCodes: ['t1', 't2', 't3', 't4', 't5'], topicCode: null }) });
  });

  it('збережена неактивна тема лишається в картці; без жодної теми зберегти не можна', async () => {
    const { el, click } = await setup({ topicCodes: ['old'] });
    expect((el.querySelector('[data-test="topic-old"]') as HTMLInputElement).checked).toBe(true);
    await click('[data-test="topic-old"]');
    expect(el.querySelector('[data-test="topics-missing"]')).not.toBeNull();
    expect((el.querySelector('[data-test="save-meta"]') as HTMLButtonElement).disabled).toBe(true);
  });

  it('завершена картка показує теми лише для читання', async () => {
    const { el } = await setup({ status: 'final', topicCodes: ['t1', 'old'] });
    expect(el.querySelector('[data-test="meta-topics"]')).toBeNull();
    expect(el.querySelector('[data-test="topics-readonly"]')?.textContent).toContain('Стара тематика');
  });

  it('завершення картки викликає finalize', async () => {
    const { click } = await setup();
    await click('[data-test="finalize"]');
    expect(finalize).toHaveBeenCalledWith({ id: 'c1' });
  });

  it('чужа картка: психологові без прав головного кнопки нотаток немає', async () => {
    const { el } = await setup({ isMine: false });
    expect(el.querySelector('[data-test="show-notes"]')).toBeNull();
    expect(el.querySelector('[data-test="show-foreign-notes"]')).toBeNull();
    expect(el.querySelector('[data-test="finalize"]')).toBeNull();
  });

  it('чужа картка: головний бачить нотатки лише після причини ≥ 10 символів, причина йде в запит', async () => {
    const { el, click, fixture } = await setup({ isMine: false }, ['psych.workspace', 'psych.staff.manage']);
    await click('[data-test="show-foreign-notes"]');
    const confirm = () => el.querySelector('[data-test="reason-confirm"]') as HTMLButtonElement;
    const reason = el.querySelector('[data-test="reason"]') as HTMLTextAreaElement;
    reason.value = 'коротко'; reason.dispatchEvent(new Event('input')); fixture.detectChanges();
    expect(confirm().disabled).toBe(true);
    reason.value = 'Планова перевірка якості'; reason.dispatchEvent(new Event('input')); fixture.detectChanges();
    expect(confirm().disabled).toBe(false);
    await click('[data-test="reason-confirm"]');
    expect(getNotes).toHaveBeenCalledWith({ id: 'c1', body: { reason: 'Планова перевірка якості' } });
    expect((el.querySelector('[data-test="notes"]') as HTMLTextAreaElement).readOnly).toBe(true);
    expect(el.querySelector('[data-test="save-notes"]')).toBeNull();
  });

  it.each([403, 404])('F-106/2: чужа консультація за прямим посиланням (%s) — «Запис недоступний», без даних і без запиту імені', async (status) => {
    const { el } = await setup({ __error: new HttpErrorResponse({ status }) });
    expect(el.querySelector('[data-test="record-unavailable"]')!.textContent).toContain('Запис недоступний');
    expect(el.querySelector('[data-test="client-data"]')).toBeNull();
    expect(el.querySelector('[data-test="reveal-name"]')).toBeNull();
  });
});
