import { TestBed } from '@angular/core/testing';
import { OnboardingService } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { checkpoint, queueTask } from '../../../../testing/onboarding-fixtures';
import { OnboardingFeatures } from '../onboarding-features';
import { MyMentees } from './my-mentees';

describe('MyMentees', () => {
  const held = vi.fn(() => of(checkpoint()));
  async function setup(list: unknown[]) {
    held.mockClear();
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), provideFakeAuth(['onboarding.my-plan']),
        { provide: OnboardingService, useValue: { listMyMentees: () => of(list), getMyOnboardingPlan: () => of({ hasPlan: false }), markOnboardingMeeting: held } }],
    });
    await TestBed.inject(OnboardingFeatures).load();
    const fixture = TestBed.createComponent(MyMentees);
    await fixture.whenStable();
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }

  it('показує підопічних з прогресом, моїми задачами й точками; зустріч позначається', async () => {
    const { fixture, el } = await setup([{
      caseId: 'c1', newcomerName: 'Тестова Новачка', positionName: 'Агроном', departmentName: 'Відділ', status: 'probation', dayNumber: 3, startDate: '2026-12-22', workEmail: 'nc@agro.example.test',
      tasksDone: 4, tasksTotal: 9, myTasks: [queueTask({ title: 'Знайомство з командою' })], forms: [],
      checkpoints: [checkpoint({ id: 'cp3', day: 3, meetingWith: 'mentor', forms: [], status: 'due' })],
    }]);
    expect(el.querySelectorAll('[data-test="mentee"]').length).toBe(1);
    expect(el.textContent).toContain('4 / 9');
    expect(el.textContent).toContain('Знайомство з командою');
    expect(el.textContent).toContain('день 3');
    (el.querySelector('[data-test="mentee-held"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(held).toHaveBeenCalledWith({ id: 'cp3', body: expect.objectContaining({ comment: null }) });
  });

  it('без підопічних — порожній стан', async () => {
    const { el } = await setup([]);
    expect(el.textContent).toContain('Підопічних немає');
  });
});
