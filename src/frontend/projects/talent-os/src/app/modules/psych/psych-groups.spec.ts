import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { GroupEventDto, PsychologyService } from 'api';
import { UiToastService } from 'ui';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { PsychGroups } from './psych-groups';

const future = new Date(Date.now() + 5 * 86400000).toISOString();
const futureEnd = new Date(Date.now() + 5 * 86400000 + 7200000).toISOString();
const past = new Date(Date.now() - 5 * 86400000).toISOString();

const base: GroupEventDto = {
  id: 'g1', kind: 'training', title: 'Тестовий тренінг', description: null, goal: null, hostStaffId: 's1', hostName: 'Тестовий Ведучий', hostExternal: null,
  startsAt: future, endsAt: futureEnd, format: 'online', location: null, meetingLink: 'https://meet.example.test/x', capacity: 10, taken: 2,
  audienceEnterpriseIds: [], selfRegistration: false, registrationClosesAt: null, status: 'draft', cancelledReason: null, cancelledAt: null,
  canEdit: true, canSeeParticipants: true, version: 7,
};
const rows: GroupEventDto[] = [
  base,
  { ...base, id: 'g2', title: 'Тестова лекція', kind: 'lecture', startsAt: past, endsAt: past, status: 'held' },
  { ...base, id: 'g3', title: 'Тестовий вебінар', kind: 'webinar', status: 'cancelled', canSeeParticipants: false },
];

describe('PsychGroups', () => {
  const api = {
    listPsychGroups: vi.fn(() => of(rows)),
    listPsychTeam: () => of([{ id: 's1', kind: 'psychologist', name: 'Тестовий Ведучий' }]),
    listPsychGroupEnterprises: () => of([{ id: 'e1', name: 'Тестове Підприємство' }, { id: 'e2', name: 'Друге Підприємство' }]),
    getPsychGroup: vi.fn((p: { id: string }) => of(rows.find((r) => r.id === p.id)!)),
    createPsychGroup: vi.fn(() => of(base)),
    updatePsychGroup: vi.fn(() => of(base)),
    announcePsychGroup: vi.fn(() => of({ ...base, status: 'announced' })),
    cancelPsychGroup: vi.fn(() => of({ ...base, status: 'cancelled', cancelledReason: 'Тестова причина' })),
    copyPsychGroup: vi.fn(() => of({ ...base, id: 'g4' })),
    listPsychGroupParticipants: vi.fn(() => of([{ id: 'p1', client: { id: 'c1', fullName: 'Учасник Вигаданий', category: 'employee', enterprise: null, department: null, position: null, source: 'manual', enterpriseId: null, code: 7 },
      status: 'registered', source: 'staff', consentVersion: 1, consentSource: 'psychologist', createdAt: future },
    { id: 'p2', client: { id: 'c2', fullName: 'Черговий Вигаданий', category: 'employee', enterprise: null, department: null, position: null, source: 'manual', enterpriseId: null, code: 8 },
      status: 'waitlisted', source: 'self', consentVersion: 1, consentSource: 'self', createdAt: future, waitlistPosition: 1 }])),
    addPsychGroupParticipant: vi.fn(() => of({})),
    removePsychGroupParticipant: vi.fn(() => of(undefined)),
    savePsychGroupAttendance: vi.fn(() => of({ ...base, id: 'g2', startsAt: past, endsAt: past, status: 'held', heldCount: 1, summary: 'Тестова нотатка' })),
    searchPsychOrgEmployees: vi.fn(() => of([{ personId: 'person-1', fullName: 'Працівник Вигаданий', enterprise: null, department: null, position: null }])),
  };

  async function setup() {
    Object.values(api).forEach((f) => (f as { mockClear?: () => void }).mockClear?.());
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), provideFakeAuth(['psych.workspace']), { provide: UiToastService, useValue: { success: vi.fn() } },
        { provide: PsychologyService, useValue: api }],
    });
    const fixture = TestBed.createComponent(PsychGroups);
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    const q = (sel: string) => el.querySelector(sel) as HTMLElement;
    const click = async (sel: string) => { q(sel).click(); fixture.detectChanges(); await fixture.whenStable(); };
    const openRow = async (title: string) => {
      const cell = [...el.querySelectorAll('[data-test="group-row"]')].find((x) => x.textContent?.includes(title)) as HTMLElement;
      cell.click(); fixture.detectChanges(); await fixture.whenStable();
    };
    return { fixture, el, q, click, openRow };
  }

  it('список ділиться на майбутні, проведені й скасовані', async () => {
    const { el, click } = await setup();
    expect(el.textContent).toContain('Тестовий тренінг');
    expect(el.textContent).not.toContain('Тестова лекція');
    await click('[data-test="groups-tab-past"]');
    expect(el.textContent).toContain('Тестова лекція');
    await click('[data-test="groups-tab-cancelled"]');
    expect(el.textContent).toContain('Тестовий вебінар');
    expect(el.textContent).not.toContain('Тестовий тренінг');
  });

  it('бічна панель: картка з посиланням, анонс і скасування з причиною', async () => {
    const { fixture, el, q, click, openRow } = await setup();
    await openRow('Тестовий тренінг');
    expect(api.getPsychGroup).toHaveBeenCalledWith({ id: 'g1' });
    expect(q('[data-test="group-card"]').textContent).toContain('https://meet.example.test/x');
    await click('[data-test="group-announce"]');
    expect(api.announcePsychGroup).toHaveBeenCalledWith({ id: 'g1' });
    await click('[data-test="group-cancel"]');
    const confirm = q('[data-test="cancel-confirm"]') as HTMLButtonElement;
    expect(confirm.disabled).toBe(true);
    const reason = q('[data-test="cancel-reason-input"]') as HTMLTextAreaElement;
    reason.value = 'Тестова причина'; reason.dispatchEvent(new Event('input')); fixture.detectChanges();
    await click('[data-test="cancel-confirm"]');
    expect(api.cancelPsychGroup).toHaveBeenCalledWith(expect.objectContaining({ id: 'g1', body: expect.objectContaining({ reason: 'Тестова причина' }) }));
    expect(el.querySelector('[data-test="cancel-reason"]')?.textContent).toContain('Тестова причина');
  });

  it('вкладки «Учасники» немає, коли психолог не веде захід', async () => {
    const { el, click, openRow } = await setup();
    await click('[data-test="groups-tab-cancelled"]');
    await openRow('Тестовий вебінар');
    expect(el.querySelector('[data-test="tab-participants"]')).toBeNull();
  });

  it('учасник додається з пошуку Org лише після позначки згоди; прибирання', async () => {
    const { fixture, q, click, openRow } = await setup();
    await openRow('Тестовий тренінг');
    await click('[data-test="tab-participants"]');
    expect(api.listPsychGroupParticipants).toHaveBeenCalledWith({ id: 'g1' });
    expect(q('[data-test="participants"]').textContent).toContain('Учасник Вигаданий');
    // Лист очікування видно психологу з позицією в черзі (PR 4).
    expect(q('[data-test="participant-queue"]').textContent).toContain('У черзі: 1');
    vi.useFakeTimers();
    try {
      const search = q('[data-test="participant-search"]') as HTMLInputElement;
      search.value = 'Прац'; search.dispatchEvent(new Event('input')); vi.advanceTimersByTime(400); fixture.detectChanges();
    } finally { vi.useRealTimers(); }
    await click('[data-test="participant-hit"]');
    expect((q('[data-test="participant-add"]') as HTMLButtonElement).disabled).toBe(true);
    await click('[data-test="participant-consent"]');
    await click('[data-test="participant-add"]');
    expect(api.addPsychGroupParticipant).toHaveBeenCalledWith({ id: 'g1', body: { personId: 'person-1', clientId: null, manualClient: null, consentGiven: true } });
    await click('[data-test="participant-remove"]');
    expect(api.removePsychGroupParticipant).toHaveBeenCalledWith({ id: 'g1', participantId: 'p1' });
  });

  it('створення: зовнішній ведучий і місткість ідуть у запит', async () => {
    const { fixture, q, click } = await setup();
    await click('[data-test="group-new"]');
    const set = (sel: string, v: string, ev = 'input') => { const i = q(sel) as HTMLInputElement; i.value = v; i.dispatchEvent(new Event(ev)); fixture.detectChanges(); };
    set('[data-test="form-title"]', 'Новий тестовий захід');
    set('[data-test="form-host"]', '', 'change');
    await click('[data-test="form-title"]');
    set('[data-test="form-host-external"]', 'Зовнішній Тренер');
    set('[data-test="form-capacity"]', '12');
    await click('[data-test="form-save"]');
    expect(api.createPsychGroup).toHaveBeenCalledWith({ body: expect.objectContaining({
      title: 'Новий тестовий захід', hostStaffId: null, hostExternal: 'Зовнішній Тренер', capacity: 12, kind: 'training' }) });
  });

  it('самозапис, закриття реєстрації й аудиторія з підприємств ідуть у запит', async () => {
    const { fixture, q, click } = await setup();
    await click('[data-test="group-new"]');
    const check = async (sel: string) => { const i = q(sel) as HTMLInputElement; i.checked = true; i.dispatchEvent(new Event('change')); fixture.detectChanges(); await fixture.whenStable(); };
    const set = (sel: string, v: string) => { const i = q(sel) as HTMLInputElement; i.value = v; i.dispatchEvent(new Event('input')); fixture.detectChanges(); };
    set('[data-test="form-title"]', 'Захід із самозаписом');
    expect(q('[data-test="form-closes-date"]')).toBeNull();
    await check('[data-test="form-self"]');
    set('[data-test="form-closes-date"] input', '2026-12-20');
    set('[data-test="form-closes-time"] input', '12:00');
    await check('[data-test="form-audience-e2"]');
    await click('[data-test="form-save"]');
    expect(api.createPsychGroup).toHaveBeenCalledWith({ body: expect.objectContaining({
      selfRegistration: true, audienceEnterpriseIds: ['e2'], registrationClosesAt: '2026-12-20T10:00:00.000Z' }) });
  });

  it('вимкнений тогл — повідомлення замість списку', async () => {
    api.listPsychGroups.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 404 })) as never);
    const { el } = await setup();
    expect(el.querySelector('[data-test="groups-off"]')).not.toBeNull();
  });

  it('«Підсумок»: позначки був/не був, фактична кількість і нотатка; повторне збереження — з версією', async () => {
    const { q, click, openRow, fixture, el } = await setup();
    await click('[data-test="groups-tab-past"]');
    await openRow('Тестова лекція');
    await click('[data-test="tab-summary"]');
    expect(el.querySelectorAll('[data-test="attendance-row"]').length).toBe(1);
    await click('[data-test="att-yes"]');
    const held = q('[data-test="held-count"]') as HTMLInputElement;
    held.value = '12'; held.dispatchEvent(new Event('input'));
    const note = q('[data-test="summary-note"]') as HTMLTextAreaElement;
    note.value = 'Тестова нотатка'; note.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    await click('[data-test="attendance-save"]');
    expect(api.savePsychGroupAttendance).toHaveBeenCalledWith({ id: 'g2', body: {
      items: [{ participantId: 'p1', attended: true }], heldCount: 12, summary: 'Тестова нотатка', version: 7 } });
  });

  it('«Підсумок» до початку заходу — лише підказка', async () => {
    const { click, openRow, el } = await setup();
    await openRow('Тестовий тренінг');
    await click('[data-test="tab-summary"]');
    expect(el.querySelector('[data-test="summary-not-started"]')).not.toBeNull();
    expect(el.querySelector('[data-test="attendance-save"]')).toBeNull();
  });
});
