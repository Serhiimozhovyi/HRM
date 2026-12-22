import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { FilesService, RecruitingService } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { AiAvailability } from '../../../core/ai/ai-availability.service';
import { CandidatePage } from './candidate-page';

const card = (over = {}) => ({
  id: 'c1', fullName: 'Вигаданенко Ольга', email: null, phones: [], city: null, sourceCode: 'site', sourceName: 'Сайт', consentGivenOn: '2026-12-01',
  mergedIntoId: null, reserveSince: null, reserveDays: null, reserveHistory: [], createdAt: '2026-12-01T10:00:00Z', createdBy: null, number: 1, files: [],
  applications: [{ id: 'a1', vacancyId: 'v1', vacancyTitle: 'Агроном', departmentName: 'Схід', stageCode: 'new', stageName: 'Резюме', status: 'active', stageEnteredAt: '', slaDueAt: null, isOverdue: false }],
  ...over,
});
const vacancy = (id: string, status = 'open') => ({ id, title: `Вакансія ${id}`, departmentName: 'Схід', status });

describe('CandidatePage', () => {
  const api = {
    getCandidate: vi.fn(() => of(card())), getCandidateProfile: vi.fn(() => of(null)), listVacancies: vi.fn(() => of([vacancy('v1'), vacancy('v2'), vacancy('v3', 'closed')])),
    applyCandidate: vi.fn(() => of({})), updateCandidate: vi.fn(() => of(card({ email: 'o@example.test' }))), uploadCandidateFile: vi.fn(() => of({})),
    getFormerEmployee: vi.fn(() => of({ isFormer: false, exitCaseId: null as string | null })), enterReserve: vi.fn(() => of({})), leaveReserve: vi.fn(() => of({})),
  };

  async function setup(perms: string[], over = {}) {
    Object.values(api).forEach((m) => m.mockClear());
    api.getCandidate.mockReturnValue(of(card(over)));
    TestBed.configureTestingModule({ providers: [
      provideRouter([]), provideTestI18n(), provideFakeAuth(perms), { provide: RecruitingService, useValue: api }, { provide: FilesService, useValue: {} },
      { provide: AiAvailability, useValue: { isAvailable: () => false, status: () => 'off', refresh: () => undefined } },
    ] });
    const f = TestBed.createComponent(CandidatePage);
    f.componentRef.setInput('id', 'c1');
    await f.whenStable();
    const el: HTMLElement = f.nativeElement;
    return { f, el, $: (t: string) => el.querySelector(`[data-test="${t}"]`) as HTMLInputElement };
  }

  it('подання на вакансію: лише відкриті, де кандидата ще немає; без email лист не надсилається', async () => {
    const { f, $ } = await setup(['recruiting.candidate.write']);
    $('to-vacancy').click();
    await f.whenStable();
    const select = $('to-vacancy-select') as unknown as HTMLSelectElement;
    expect([...select.options].map((o) => o.value)).toEqual(['', 'v2']);
    select.value = 'v2';
    select.dispatchEvent(new Event('change'));
    await f.whenStable();
    $('to-vacancy-confirm').click();
    await f.whenStable();
    expect(api.applyCandidate).toHaveBeenCalledWith({ id: 'v2', body: { candidateId: 'c1', sendLetter: false } });
    expect(api.getCandidate).toHaveBeenCalledTimes(2);
    expect($('to-vacancy-select')).toBeNull();
  });

  it('резерв: режим для активних заявок обов\'язковий; вихід — з необов\'язковою причиною (Q-120)', async () => {
    const a = await setup(['recruiting.candidate.write']);
    a.$('reserve-enter').click();
    await a.f.whenStable();
    expect((a.$('reserve-confirm') as unknown as HTMLButtonElement).disabled).toBe(true);
    a.$('reserve-keep_applications').dispatchEvent(new Event('change'));
    await a.f.whenStable();
    a.$('reserve-confirm').click();
    await a.f.whenStable();
    expect(api.enterReserve).toHaveBeenCalledWith({ id: 'c1', body: { mode: 'keep_applications' } });
    expect(api.getCandidate).toHaveBeenCalledTimes(2);

    TestBed.resetTestingModule();
    const b = await setup(['recruiting.candidate.write'], { reserveSince: '2026-12-10T10:00:00Z', reserveDays: 12, reserveHistory: [{ action: 'added', at: '2026-12-10T10:00:00Z', byName: 'Олена Рекрутер', reason: null }] });
    expect(b.$('reserve-state').textContent).toContain('12 дн.');
    expect(b.$('reserve-history').textContent).toContain('Олена Рекрутер');
    b.$('reserve-leave').click();
    await b.f.whenStable();
    b.$('reserve-confirm').click();
    await b.f.whenStable();
    expect(api.leaveReserve).toHaveBeenCalledWith({ id: 'c1', body: { reason: null } });
  });

  it('резерв лише для читання — без кнопок', async () => {
    const { $ } = await setup(['recruiting.candidate.read']);
    expect($('reserve-card')).not.toBeNull();
    expect($('reserve-enter')).toBeNull();
    expect(api.getFormerEmployee).not.toHaveBeenCalled();
  });

  it('колишній працівник: рекрутеру — лише факт, HRBP — посилання на справу (Q-72)', async () => {
    api.getFormerEmployee.mockReturnValue(of({ isFormer: true, exitCaseId: null }));
    const a = await setup(['recruiting.candidate.write']);
    expect(a.$('former-employee').textContent).toContain('зверніться до HRBP');
    expect(a.$('former-exit-case')).toBeNull();
    TestBed.resetTestingModule();
    api.getFormerEmployee.mockReturnValue(of({ isFormer: true, exitCaseId: 'x1' }));
    const b = await setup(['offboarding.reason.read']);
    expect(b.$('former-exit-case').getAttribute('href')).toBe('/offboarding/x1');
    api.getFormerEmployee.mockReturnValue(of({ isFormer: false, exitCaseId: null }));
  });

  it('зміна контактів: телефони через кому, картка оновлюється', async () => {
    const { f, el, $ } = await setup(['recruiting.candidate.write']);
    $('contacts-edit').click();
    await f.whenStable();
    for (const [k, v] of [['contacts-email', 'o@example.test'], ['contacts-phones', '0501112233, 0671112233']]) { $(k).value = v; $(k).dispatchEvent(new Event('input')); }
    $('contacts-save').click();
    await f.whenStable();
    expect(api.updateCandidate).toHaveBeenCalledWith({ id: 'c1', body: { fullName: 'Вигаданенко Ольга', email: 'o@example.test', city: null, phones: ['0501112233', '0671112233'] } });
    expect(el.textContent).toContain('o@example.test');
    expect($('contacts-email')).toBeNull();
  });

  it('без права зміни й для об\'єднаної картки дій немає', async () => {
    const read = await setup([]);
    expect(read.$('to-vacancy')).toBeNull();
    expect(read.$('contacts-edit')).toBeNull();
    expect(read.$('file-add')).toBeNull();
    TestBed.resetTestingModule();
    const merged = await setup(['recruiting.candidate.write'], { mergedIntoId: 'c2' });
    expect(merged.$('to-vacancy')).toBeNull();
    expect(merged.$('contacts-edit')).toBeNull();
    expect(merged.$('file-add')).toBeNull();
  });
});
