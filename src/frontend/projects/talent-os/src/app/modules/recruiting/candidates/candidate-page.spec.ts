import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { FilesService, RecruitingService } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { AiAvailability } from '../../../core/ai/ai-availability.service';
import { CandidatePage } from './candidate-page';

const card = (over = {}) => ({
  id: 'c1', fullName: 'Вигаданенко Ольга', email: null, phones: [], city: null, sourceCode: 'site', sourceName: 'Сайт', consentGivenOn: '2026-12-01',
  mergedIntoId: null, createdAt: '2026-12-01T10:00:00Z', createdBy: null, number: 1, files: [],
  applications: [{ id: 'a1', vacancyId: 'v1', vacancyTitle: 'Агроном', departmentName: 'Схід', stageCode: 'new', stageName: 'Резюме', status: 'active', stageEnteredAt: '', slaDueAt: null, isOverdue: false }],
  ...over,
});
const vacancy = (id: string, status = 'open') => ({ id, title: `Вакансія ${id}`, departmentName: 'Схід', status });

describe('CandidatePage', () => {
  const api = {
    getCandidate: vi.fn(() => of(card())), getCandidateProfile: vi.fn(() => of(null)), listVacancies: vi.fn(() => of([vacancy('v1'), vacancy('v2'), vacancy('v3', 'closed')])),
    applyCandidate: vi.fn(() => of({})), updateCandidate: vi.fn(() => of(card({ email: 'o@example.test' }))), uploadCandidateFile: vi.fn(() => of({})),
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
