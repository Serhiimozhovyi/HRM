import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { CandidateMatchDto, RecruitingService } from 'api';
import { of } from 'rxjs';
import { provideTestI18n } from '../../../../testing/test-providers';
import { CandidateForm } from './candidate-form';

const MATCH: CandidateMatchDto = {
  id: 'c-old', fullName: 'Олександр Щербина', email: 'o@x.ua', phones: ['380501112233'], reasons: ['email', 'name'], nameSimilarity: 0.8,
};

describe('CandidateForm — панель збігів', () => {
  const api = {
    listSources: vi.fn(), matchCandidates: vi.fn(), createCandidate: vi.fn(), uploadCandidateFile: vi.fn(), applyCandidate: vi.fn(),
  };

  function setup(matches: CandidateMatchDto[], vacancyId?: string) {
    Object.values(api).forEach((m) => m.mockReset());
    api.listSources.mockReturnValue(of([{ code: 'work_ua', name: 'work.ua' }]));
    api.matchCandidates.mockReturnValue(of(matches));
    api.createCandidate.mockReturnValue(of({ id: 'c-new' }));
    api.uploadCandidateFile.mockReturnValue(of({}));
    api.applyCandidate.mockReturnValue(of({}));
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n(), { provide: RecruitingService, useValue: api }] });
    const nav = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const f = TestBed.createComponent(CandidateForm);
    if (vacancyId) f.componentRef.setInput('vacancyId', vacancyId);
    return { f, nav, el: f.nativeElement as HTMLElement };
  }

  async function fill(f: ReturnType<typeof setup>['f'], el: HTMLElement) {
    await f.whenStable();
    const set = (sel: string, v: string) => {
      const i = el.querySelector(sel) as HTMLInputElement;
      i.value = v;
      i.dispatchEvent(new Event(i.tagName === 'SELECT' ? 'change' : 'input'));
    };
    set('[data-test="full-name"]', 'Oleksandr Shcherbyna');
    set('[data-test="email"]', 'o@x.ua');
    set('[data-test="source"]', 'work_ua');
    (el.querySelector('[data-test="save"]') as HTMLButtonElement).click();
    await f.whenStable();
  }

  it('є збіги: показує панель і не зберігає, доки рекрутер не вибрав', async () => {
    const { f, el } = setup([MATCH]);
    await fill(f, el);
    expect(api.matchCandidates).toHaveBeenCalledWith({ body: { fullName: 'Oleksandr Shcherbyna', email: 'o@x.ua', phones: [] } });
    expect(el.querySelector('[data-test="match-panel"]')).not.toBeNull();
    expect(el.textContent).toContain('той самий email');
    expect(api.createCandidate).not.toHaveBeenCalled();
  });

  it('«Це той самий» використовує наявного й додає його на вакансію', async () => {
    const { f, el, nav } = setup([MATCH], 'v1');
    await fill(f, el);
    (el.querySelector('[data-test="use-existing"]') as HTMLButtonElement).click();
    await f.whenStable();
    expect(api.createCandidate).not.toHaveBeenCalled();
    expect(api.applyCandidate).toHaveBeenCalledWith({ id: 'v1', body: { candidateId: 'c-old', sendLetter: true } });
    expect(nav).toHaveBeenCalledWith(['/recruiting/vacancies', 'v1']);
  });

  it('«Новий кандидат» створює запис попри збіги', async () => {
    const { f, el, nav } = setup([MATCH]);
    await fill(f, el);
    (el.querySelector('[data-test="create-new"]') as HTMLButtonElement).click();
    await f.whenStable();
    expect(api.createCandidate).toHaveBeenCalledTimes(1);
    expect(api.createCandidate.mock.calls[0][0].body).toMatchObject({ fullName: 'Oleksandr Shcherbyna', sourceCode: 'work_ua' });
    expect(nav).toHaveBeenCalledWith(['/recruiting/candidates', 'c-new']);
  });

  it('збігів немає: зберігає одразу', async () => {
    const { f, el } = setup([]);
    await fill(f, el);
    expect(el.querySelector('[data-test="match-panel"]')).toBeNull();
    expect(api.createCandidate).toHaveBeenCalledTimes(1);
  });
});
