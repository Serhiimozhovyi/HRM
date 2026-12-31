import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { CandidateApplicationDto, CandidateDto, CandidateListItemDto, RecruitingService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { CandidateList } from './candidate-list';
import { CandidatePeek } from './candidate-peek';

const app = (id: string, vacancyTitle: string, stageName: string, status = 'active'): CandidateApplicationDto => ({
  id, vacancyId: `v-${id}`, vacancyTitle, departmentName: 'Полтава', stage: 'screening', stageName, status,
  isOverdue: false, slaDueAt: null, stageEnteredAt: '2026-12-08T10:00:00Z',
});
const cand = (applications: CandidateApplicationDto[]): CandidateDto => ({
  id: 'c1', number: 1, fullName: 'Тест Кандидат', email: 'test@example.com', phones: ['+380000000001'], city: 'Полтава',
  sourceCode: 'site', sourceName: 'Сайт', consentGivenOn: '2026-12-01', createdAt: '2026-12-01T00:00:00Z', createdBy: null, reserveHistory: [],
  files: [], mergedIntoId: null, applications,
});

describe('CandidatePeek (F-004)', () => {
  const getCandidate = vi.fn();
  const getApplication = vi.fn();

  function setup(answer: unknown) {
    getCandidate.mockReset().mockReturnValue(answer);
    getApplication.mockReset().mockReturnValue(of());
    TestBed.configureTestingModule({ providers: [
      provideRouter([]), provideTestI18n(), provideFakeAuth(['recruiting.application.move']),
      { provide: RecruitingService, useValue: { getCandidate, getApplication, getShortlist: () => of() } },
    ] });
    const f = TestBed.createComponent(CandidatePeek);
    f.componentRef.setInput('candidateId', 'c1');
    return { f, el: f.nativeElement as HTMLElement };
  }

  it('один активний найм — одразу панель цього найму без вибору', async () => {
    const { f, el } = setup(of(cand([app('a1', 'Агроном', 'Скринінг'), app('a0', 'Механік', 'Відмова', 'rejected')])));
    await f.whenStable();
    const peek = el.querySelector('app-application-peek');
    expect(peek).not.toBeNull();
    expect(getApplication).toHaveBeenCalledWith({ id: 'a1' }, expect.anything());
    expect(el.querySelector('[data-test="cand-chooser"]')).toBeNull();
  });

  it('два активні найми — спершу вибір із вакансією й етапом; без вибору найм не відкривається', async () => {
    const { f, el } = setup(of(cand([app('a1', 'Агроном', 'Скринінг'), app('a2', 'Інженер', 'Інтерв\'ю HR')])));
    await f.whenStable();
    const choices = [...el.querySelectorAll<HTMLButtonElement>('[data-test="cand-choice"]')];
    expect(choices.map((c) => c.textContent)).toEqual([expect.stringContaining('Агроном'), expect.stringContaining('Інженер')]);
    expect(choices[1].textContent).toContain('Інтерв\'ю HR');
    expect(el.querySelector('app-application-peek')).toBeNull();
    expect(getApplication).not.toHaveBeenCalled();
    choices[1].click();
    await f.whenStable();
    expect(getApplication).toHaveBeenCalledWith({ id: 'a2' }, expect.anything());
  });

  it('без активних наймів — дані кандидата й «Немає доступних активних наймів», без кнопок етапу', async () => {
    const { f, el } = setup(of(cand([app('a0', 'Механік', 'Відмова', 'rejected')])));
    await f.whenStable();
    expect(el.querySelector('[data-test="cand-no-active"]')!.textContent).toContain('Немає доступних активних наймів');
    expect(el.querySelector('[data-test="cand-info"]')!.textContent).toContain('test@example.com');
    expect(el.querySelector('[data-test="peek-next"], [data-test="peek-move"], [data-test="peek-reject"]')).toBeNull();
  });

  it.each([403, 404])('%s — «Запис недоступний»', async (status) => {
    const { f, el } = setup(throwError(() => new HttpErrorResponse({ status })));
    await f.whenStable();
    expect(el.querySelector('[data-test="peek-unavailable"]')!.textContent).toContain('Запис недоступний');
    expect(el.querySelector('[data-test="peek-retry"]')).toBeNull();
  });
});

describe('CandidateList — швидка картка', () => {
  const row: CandidateListItemDto = { id: 'c1', fullName: 'Тест Кандидат', email: null, phones: [], city: null, sourceCode: 'site', createdAt: '2026-12-01T00:00:00Z' } as unknown as CandidateListItemDto;

  it('рядок відкриває панель без переходу (?peek), Esc повертає фокус на рядок реєстру', async () => {
    TestBed.configureTestingModule({ providers: [
      provideRouter([{ path: '**', component: CandidateList }]), provideTestI18n(), provideFakeAuth([]),
      { provide: RecruitingService, useValue: {
        searchCandidates: () => of({ items: [row], nextCursor: null }), listCandidateViews: () => of([]), listStages: () => of([]),
        getCandidate: () => of(cand([app('a1', 'Агроном', 'Скринінг')])), getApplication: () => of(), getShortlist: () => of(),
      } },
    ] });
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/recruiting/candidates', CandidateList);
    const el = harness.routeNativeElement as HTMLElement;
    document.body.appendChild(harness.fixture.nativeElement);
    const tr = el.querySelector<HTMLElement>('tr[data-row="c1"]')!;
    tr.click();
    await harness.fixture.whenStable();
    expect(TestBed.inject(Router).url).toBe('/recruiting/candidates?peek=c1');
    expect(el.querySelector('app-application-peek')).not.toBeNull();
    expect(tr.classList).toContain('active');

    el.querySelector<HTMLElement>('[data-test="drawer"]')!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    await harness.fixture.whenStable();
    await new Promise((r) => setTimeout(r, 10));
    expect(el.querySelector('app-application-peek')).toBeNull();
    expect(document.activeElement).toBe(el.querySelector('tr[data-row="c1"]'));
    harness.fixture.nativeElement.remove();
  });
});
