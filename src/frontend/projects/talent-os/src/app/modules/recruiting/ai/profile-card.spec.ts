import { TestBed } from '@angular/core/testing';
import { ProfileDto, RecruitingService } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { ProfileCard } from './profile-card';

const empty: ProfileDto = { candidateId: 'c1', exists: false, summary: null, totalExperienceYears: null, skills: [], languages: [], experience: [],
  education: [], source: null, aiTaskId: null, model: null, updatedAt: null };

describe('ProfileCard (ручний профіль без AI)', () => {
  const get = vi.fn(); const put = vi.fn();
  function setup(perms: string[], profile = empty) {
    get.mockReset().mockReturnValue(of(profile));
    put.mockReset().mockImplementation(({ body }) => of({ ...empty, exists: true, source: 'manual', summary: body.summary, skills: body.skills }));
    TestBed.configureTestingModule({ providers: [provideTestI18n(), provideFakeAuth(perms), { provide: RecruitingService, useValue: { getCandidateProfile: get, putCandidateProfile: put } }] });
    const f = TestBed.createComponent(ProfileCard);
    f.componentRef.setInput('candidateId', 'c1');
    return { f, el: f.nativeElement as HTMLElement };
  }

  it('порожній профіль: підказка; рекрутер заповнює вручну й зберігає', async () => {
    const { f, el } = setup(['recruiting.candidate.write']);
    await f.whenStable();
    expect(el.querySelector('[data-test="profile-empty"]')).not.toBeNull();
    (el.querySelector('[data-test="profile-edit"]') as HTMLButtonElement).click();
    await f.whenStable();
    const set = (sel: string, v: string) => { const i = el.querySelector(sel) as HTMLInputElement; i.value = v; i.dispatchEvent(new Event('input')); };
    set('[data-test="profile-summary"]', 'Бухгалтер');
    set('[data-test="profile-years"]', '3,5');
    set('[data-test="profile-skills"]', 'Excel\n1С');
    set('[data-test="profile-experience"]', 'Бухгалтер | ТОВ Тест | 2020 | Облік');
    (el.querySelector('[data-test="profile-save"]') as HTMLButtonElement).click();
    expect(put).toHaveBeenCalledTimes(1);
    expect(put.mock.calls[0][0]).toEqual({ id: 'c1', body: expect.objectContaining({
      summary: 'Бухгалтер', totalExperienceYears: 3.5, skills: ['Excel', '1С'],
      experience: [{ position: 'Бухгалтер', company: 'ТОВ Тест', years: '2020', description: 'Облік' }],
    }) });
    await f.whenStable();
    expect(el.querySelector('[data-test="profile-summary"]')).toBeNull();
  });

  it('профіль від AI має позначку AI; без права запису редагування немає', async () => {
    const { f, el } = setup(['recruiting.candidate.read'], { ...empty, exists: true, source: 'ai', model: 'claude-test', summary: 'Текст', updatedAt: '2026-12-09T10:00:00Z' });
    await f.whenStable();
    expect(el.querySelector('ui-ai-badge')).not.toBeNull();
    expect(el.querySelector('[data-test="profile-edit"]')).toBeNull();
    expect(el.textContent).toContain('Текст');
  });
});
