import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter, withComponentInputBinding } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { TranslocoService } from '@jsverse/transloco';
import { VeteranCaseDto, VeteranPostDto, VeteranRequestDto, VeteransService } from 'api';
import { firstValueFrom, of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { VETERANS_ROUTES } from './veterans.routes';

// Лише вигадані дані.
const C = '11111111-1111-1111-1111-111111111111';
const READ = 'veterans.case.read', WRITE = 'veterans.case.write', REVEAL = 'veterans.case.reveal', REVIEW = 'veterans.post.review', MANAGE = 'veterans.monitoring.manage';
const req = (over: Partial<VeteranRequestDto> = {}): VeteranRequestDto => ({
  id: 'q1', number: 1, title: 'Тестове звернення', topic: 'documents', status: 'in_progress', closedOn: null, isOverdue: false, nextAction: null, nextActionMissing: true,
  openedOn: '2026-11-02', outcome: null, version: 3, ...over,
});
const card = (over: Partial<VeteranCaseDto> = {}): VeteranCaseDto => ({
  id: C, code: 7, category: 'demobilized', stage: 'active', closeReason: null, closedOn: null, consentGivenOn: '2026-12-10', coordinator: { userId: 'u1', name: 'Тест Координатор' },
  departmentName: 'Тестовий підрозділ', employmentEnded: false, hasDeliveryEmail: true, nextAction: null, nextMeetingOn: '2027-01-15', openRequests: 1, openedOn: '2026-12-10', overdueActions: 0,
  preferredContact: 'phone', requests: [req()], source: 'manual', subscribePosts: false, version: 5, ...over,
});
const post = (over: Partial<VeteranPostDto> = {}): VeteranPostDto => ({
  id: 'p1', title: 'Тестовий матеріал', audience: 'veterans', category: 'benefits', createdAt: '2026-12-11T09:00:00Z', origin: 'ai', sourceUrl: 'https://example.org/news', status: 'draft',
  suggestedChannels: ['telegram'], value: null, version: 2, ai: null, deadlines: null, forWhom: 'Тест', foundItem: null, history: [], publications: [], publishedAt: null, rejectReason: null,
  reviewedAt: null, reviewedBy: null, whatHappened: 'Перша редакція', whatToDo: 'Подати', whatYouGet: 'Виплату', ...over,
});
const problem = (status: number, code: string, more: object = {}) => throwError(() => new HttpErrorResponse({ status, error: { code, title: `Сервер: ${code}`, ...more } }));

describe('Ветерани: справи, матеріали, моніторинг', () => {
  const api = Object.fromEntries([
    'listVeteranCases', 'getVeteranCase', 'searchVeteranPeople', 'createVeteranCase', 'updateVeteranCase', 'closeVeteranCase', 'reopenVeteranCase', 'readVeteranCasePerson',
    'listVeteranCaseHistory', 'addVeteranCaseNote', 'listVeteranCoordinators', 'createVeteranRequest', 'updateVeteranRequest', 'changeVeteranRequestStatus',
    'listVeteranPosts', 'getVeteranPost', 'approveVeteranPost', 'rejectVeteranPost', 'updateVeteranPost', 'createVeteranPost', 'previewVeteranPost', 'markVeteranPublicationDone', 'retryVeteranPublication',
    'listVeteranSources', 'createVeteranSource', 'updateVeteranSource', 'listVeteranMonitoringRuns', 'startVeteranMonitoringRun',
  ].map((k) => [k, vi.fn()]));
  beforeEach(() => {
    for (const f of Object.values(api)) f.mockReset();
    api['listVeteranCases'].mockReturnValue(of({ items: [], nextCursor: null, total: 0 }));
    api['getVeteranCase'].mockReturnValue(of(card()));
    api['listVeteranCaseHistory'].mockReturnValue(of({ items: [], nextCursor: null }));
    api['listVeteranPosts'].mockReturnValue(of({ items: [], nextCursor: null, total: 0 }));
    api['getVeteranPost'].mockReturnValue(of(post()));
    api['listVeteranSources'].mockReturnValue(of([]));
    api['listVeteranMonitoringRuns'].mockReturnValue(of({ items: [], nextCursor: null }));
  });

  async function mount(perms: string[], url: string) {
    TestBed.configureTestingModule({ providers: [
      provideRouter([{ path: 'veterans', children: VETERANS_ROUTES }, { path: 'forbidden', children: [] }], withComponentInputBinding()), provideTestI18n(), provideFakeAuth(perms),
      { provide: VeteransService, useValue: api },
    ] });
    await firstValueFrom(TestBed.inject(TranslocoService).load('uk'));
    const h = await RouterTestingHarness.create();
    await h.navigateByUrl(url);
    const stable = async () => { for (let i = 0; i < 3; i++) { await new Promise((r) => setTimeout(r)); await h.fixture.whenStable(); } };
    await stable();
    const el = h.fixture.nativeElement as HTMLElement;
    const $ = (t: string) => el.querySelector<HTMLElement>(`[data-test="${t}"]`);
    const click = async (t: string) => { $(t)!.click(); await stable(); };
    const type = async (t: string, value: string, event = 'input') => {
      const host = $(t)!;
      const f = (host.matches('input,select,textarea') ? host : host.querySelector('input')) as HTMLInputElement;
      f.value = value;
      f.dispatchEvent(new Event(event));
      await stable();
    };
    return { el, $, click, type, stable, url: () => TestBed.inject(Router).url };
  }

  it("нова справа: ім'я йде лише в тіло пошуку, в адресі його немає; повтор після збою — з тим самим ключем", async () => {
    api['searchVeteranPeople'].mockReturnValue(of([{ personId: 'x1', fullName: 'Тестенко Тест', departmentName: 'Тестовий', positionName: 'Агроном', hasActiveCase: false }]));
    api['createVeteranCase'].mockReturnValueOnce(problem(500, '')).mockReturnValue(of(card()));
    const { $, click, type, url } = await mount([READ, WRITE, REVEAL], '/veterans/cases');
    await click('case-new');
    await type('person-q', 'Те');
    await click('person-find');
    expect(api['searchVeteranPeople']).not.toHaveBeenCalled();
    await type('person-q', 'Тестенко');
    await click('person-find');
    expect(api['searchVeteranPeople'].mock.calls[0][0]).toEqual({ body: { q: 'Тестенко' } });
    expect(decodeURIComponent(url())).toBe('/veterans/cases');
    await click('create-save');
    expect($('create-error')!.textContent).toContain('оберіть людину');
    await click('person-option');
    await type('create-consent', '10.12.2026');
    await type('create-category', 'veteran', 'change');
    await click('create-save');
    await click('create-save');
    const [a, b] = api['createVeteranCase'].mock.calls.map((c) => c[0]);
    expect(a.body).toEqual(expect.objectContaining({ personId: 'x1', consentGivenOn: '2026-12-10', category: 'veteran', coordinatorUserId: null }));
    expect(a['Idempotency-Key']).toBe(b['Idempotency-Key']);
    expect(url()).toBe(`/veterans/cases/${C}/card`);
  });

  it('без права відкривати імена нової справи не створити; без права читання справ сторінки немає', async () => {
    const { $ } = await mount([READ, WRITE], '/veterans/cases');
    expect($('case-new')).toBeNull();
    TestBed.resetTestingModule();
    const other = await mount([REVIEW], '/veterans/cases');
    expect(other.url()).toBe('/forbidden');
  });

  it('людину читаємо лише на кнопку; без права кнопки немає', async () => {
    api['readVeteranCasePerson'].mockReturnValue(of({ fullName: 'Тестенко Тест', departmentName: null, positionName: null, workEmail: null, deliveryEmail: null }));
    const page = await mount([READ, REVEAL], `/veterans/cases/${C}/card`);
    expect(api['readVeteranCasePerson']).not.toHaveBeenCalled();
    expect(api['listVeteranCaseHistory']).not.toHaveBeenCalled();
    expect(page.$('case-edit')).toBeNull();
    await page.click('case-person-show');
    expect(page.$('case-person')!.textContent).toContain('Тестенко');
    await page.click('case-person-hide');
    expect(page.$('case-person')).toBeNull();
    TestBed.resetTestingModule();
    const reader = await mount([READ], `/veterans/cases/${C}/card`);
    expect(reader.$('case-person-show')).toBeNull();
  });

  it('зміна справи надсилає лише змінене; після конфлікту введене лишається, а версія нова', async () => {
    api['updateVeteranCase'].mockReturnValueOnce(problem(409, 'veteran_case_version_conflict')).mockReturnValue(of(card({ version: 10 })));
    const { $, click, type } = await mount([READ, WRITE], `/veterans/cases/${C}/card`);
    await click('case-edit');
    await type('edit-stage', 'adaptation', 'change');
    await type('edit-meeting', '');
    // Тим часом інша людина змінила категорію.
    api['getVeteranCase'].mockReturnValue(of(card({ version: 9, category: 'veteran' })));
    await click('edit-save');
    expect(api['updateVeteranCase'].mock.calls[0][0].body).toEqual({
      version: 5, category: null, stage: 'adaptation', preferredContact: null, nextMeetingOn: null, consentGivenOn: null, subscribePosts: null, deliveryEmail: null, clearMeeting: true,
    });
    expect($('edit-error')!.textContent).toContain('змінила інша людина');
    expect(($('edit-stage') as HTMLSelectElement).value).toBe('adaptation');
    await click('edit-save');
    expect(api['updateVeteranCase'].mock.calls[1][0].body).toEqual(expect.objectContaining({ version: 9, category: null, stage: 'adaptation' }));
    expect($('edit-save')).toBeNull();
  });

  it('закриття вимагає причини й показує відмову сервера; закриту справу можна лише відкрити знову', async () => {
    api['closeVeteranCase'].mockReturnValueOnce(problem(409, 'veteran_case_open_requests')).mockReturnValue(of(card({ stage: 'closed', closeReason: 'declined', closedOn: '2026-12-20', version: 6 })));
    const { $, click, type } = await mount([READ, WRITE], `/veterans/cases/${C}/card`);
    await click('case-close');
    expect(($('case-action-confirm') as HTMLButtonElement).disabled).toBe(true);
    await type('close-reason', 'declined', 'change');
    await click('case-action-confirm');
    expect($('case-action-error')!.textContent).toContain('veteran_case_open_requests');
    await click('case-action-confirm');
    expect(api['closeVeteranCase'].mock.lastCall![0]).toEqual({ id: C, body: { version: 5, reason: 'declined' } });
    for (const t of ['case-edit', 'request-new', 'request-status']) expect($(t)).toBeNull();
    expect($('case-reopen')).not.toBeNull();
  });

  it('статус «Виконано» — лише з підсумком; нове звернення без строку дії не йде на сервер', async () => {
    api['changeVeteranRequestStatus'].mockReturnValue(of(req({ status: 'done' })));
    const { $, click, type } = await mount([READ, WRITE], `/veterans/cases/${C}/card`);
    await click('request-status');
    await type('status-to', 'done', 'change');
    expect(($('status-save') as HTMLButtonElement).disabled).toBe(true);
    await type('status-outcome', 'resolved', 'change');
    await click('status-save');
    expect(api['changeVeteranRequestStatus'].mock.calls[0][0]).toEqual({ id: 'q1', body: { version: 3, status: 'done', outcome: 'resolved' } });
    await click('request-new');
    await type('request-topic', 'legal', 'change');
    await type('request-title', 'Тест');
    await type('request-action', 'Подзвонити');
    await click('request-save');
    expect($('request-error')).not.toBeNull();
    expect(api['createVeteranRequest']).not.toHaveBeenCalled();
  });

  it('історія: лише на вкладці, коди — словами, id людей не показуємо; нотатка перечитує її', async () => {
    api['listVeteranCaseHistory'].mockReturnValue(of({ nextCursor: null, items: [{ id: 'e1', at: '2026-12-12T08:00:00Z', kind: 'handed_over', actor: null, requestId: null, note: null,
      changes: [{ field: 'coordinator', was: C, became: C }, { field: 'stage', was: 'intake', became: 'active' }] }] }));
    api['addVeteranCaseNote'].mockReturnValue(of({}));
    const { $, click, type } = await mount([READ, WRITE], `/veterans/cases/${C}/card`);
    await click('tab-history');
    expect($('case-history')!.textContent).toMatch(/Знайомство → Активний супровід/);
    expect($('case-history')!.textContent).not.toContain('1111');
    await type('note-text', 'Тестова нотатка');
    await click('note-save');
    expect(api['addVeteranCaseNote'].mock.calls[0][0].body).toEqual({ text: 'Тестова нотатка', requestId: null });
    expect(api['listVeteranCaseHistory']).toHaveBeenCalledTimes(2);
  });

  it('матеріал публікує лише підтвердження людини; змінений кимось текст показуємо до повторного погодження', async () => {
    api['approveVeteranPost'].mockReturnValue(problem(409, 'veteran_post_version_conflict'));
    const { $, click } = await mount([REVIEW], '/veterans/posts?post=p1');
    expect($('panel-content')!.textContent).toContain('Перша редакція');
    await click('post-approve');
    expect(api['approveVeteranPost']).not.toHaveBeenCalled();
    api['getVeteranPost'].mockReturnValue(of(post({ version: 3, whatHappened: 'Друга редакція' })));
    await click('dialog-confirm');
    expect(api['approveVeteranPost'].mock.calls[0][0]).toEqual({ id: 'p1', body: { version: 2, channels: ['telegram'] } });
    expect($('dialog-confirm')).toBeNull();
    expect($('panel-error')!.textContent).toContain('змінила інша людина');
    expect($('panel-content')!.textContent).toContain('Друга редакція');
    expect(api['approveVeteranPost']).toHaveBeenCalledTimes(1);
  });

  it('публікації: ручну в Telegram позначають виконаною, невдалу розсилку повторюють', async () => {
    const pub = { adapter: 'manual', doneAt: null, doneBy: null, externalUrl: null, failureReason: null, recipientsCount: null };
    const p = post({ status: 'approved', publications: [{ ...pub, id: 'a', channel: 'telegram', status: 'pending' }, { ...pub, id: 'b', channel: 'email', status: 'failed' }] });
    api['getVeteranPost'].mockReturnValue(of(p));
    api['markVeteranPublicationDone'].mockReturnValue(of(p));
    api['retryVeteranPublication'].mockReturnValue(of(p));
    const { $, click, type } = await mount([REVIEW], '/veterans/posts?post=p1');
    for (const t of ['post-approve', 'post-edit', 'post-reject']) expect($(t)).toBeNull();
    await click('publication-done');
    await type('dialog-text', 'https://t.me/test/1');
    await click('dialog-confirm');
    expect(api['markVeteranPublicationDone'].mock.calls[0][0]).toEqual({ id: 'a', body: { externalUrl: 'https://t.me/test/1' } });
    await click('publication-retry');
    await click('dialog-confirm');
    expect(api['retryVeteranPublication'].mock.calls[0][0]).toEqual({ id: 'b' });
  });

  it('бот не опублікував: причина, повтор з попередженням про дубль або позначка вручну', async () => {
    const pub = { adapter: 'stub', doneAt: null, doneBy: null, externalUrl: null, failureReason: 'telegram_unknown', recipientsCount: null };
    api['getVeteranPost'].mockReturnValue(of(post({ status: 'approved', publications: [{ ...pub, id: 'a', channel: 'telegram', status: 'failed' }] })));
    const { $, click } = await mount([REVIEW], '/veterans/posts?post=p1');
    expect($('publication-failed')!.textContent).toContain('допис міг вийти');
    expect($('publication-done')).not.toBeNull();
    await click('publication-retry');
    expect(document.body.textContent).toContain('інакше він вийде двічі');
  });

  it('правка матеріалу: посилання в тексті не приймаємо, надсилаємо лише змінене', async () => {
    api['updateVeteranPost'].mockReturnValue(of(post({ version: 3 })));
    const { click, type } = await mount([REVIEW], '/veterans/posts?post=p1');
    await click('post-edit');
    await type('post-whatToDo', 'Деталі: https://example.org');
    await click('post-save');
    expect(api['updateVeteranPost']).not.toHaveBeenCalled();
    await type('post-whatToDo', 'Подати заяву');
    await click('post-save');
    expect(api['updateVeteranPost'].mock.calls[0][0].body).toEqual({
      version: 2, title: null, whatHappened: null, forWhom: null, whatYouGet: null, whatToDo: 'Подати заяву', deadlines: null, sourceUrl: null, audience: null, category: null, suggestedChannels: null,
    });
  });

  it('моніторинг: погоджувач лише дивиться; керівник запускає перевірку й бачить, що вона вже триває', async () => {
    const viewer = await mount([REVIEW], '/veterans/monitoring');
    expect(viewer.$('run-start')).toBeNull();
    expect(viewer.$('source-new')).toBeNull();
    TestBed.resetTestingModule();
    api['startVeteranMonitoringRun'].mockReturnValue(problem(409, 'veteran_monitoring_in_progress'));
    const { $, click } = await mount([MANAGE], '/veterans/monitoring');
    api['listVeteranMonitoringRuns'].mockReturnValue(of({ nextCursor: null, items: [{ id: 'r1', trigger: 'schedule', status: 'running', aiTaskId: null, createdAt: '2026-12-22T06:00:00Z', draftedCount: 0,
      finishedAt: null, newCount: 0, reviewedCount: 0, runOn: '2026-12-22', skippedCount: 0 }] }));
    await click('run-start');
    expect(api['startVeteranMonitoringRun'].mock.calls[0][0]['Idempotency-Key']).toBeTruthy();
    expect($('run-error')).not.toBeNull();
    expect(($('run-start') as HTMLButtonElement).disabled).toBe(true);
  });

  it('джерело: незмінені адреса й домени не надсилаються', async () => {
    api['listVeteranSources'].mockReturnValue(of([{ id: 's1', name: 'Тест', url: 'https://example.org/', kind: 'site', domains: ['example.org'], active: true, lastCheckedAt: null, lastNote: null, lastStatus: null }]));
    api['updateVeteranSource'].mockReturnValue(of({}));
    const { click } = await mount([MANAGE], '/veterans/monitoring?tab=sources');
    await click('source-edit');
    await click('source-active');
    await click('source-save');
    expect(api['updateVeteranSource'].mock.calls[0][0]).toEqual({ id: 's1', body: { name: 'Тест', url: null, kind: 'site', domains: null, active: false } });
  });
});
