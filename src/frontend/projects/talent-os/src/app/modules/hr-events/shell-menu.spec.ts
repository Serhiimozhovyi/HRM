import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { AiAvailability } from '../../core/ai/ai-availability.service';
import { RealtimeService } from '../../core/realtime/realtime.service';
import { NotificationsStore } from '../../core/notifications/notifications.store';
import { NavModel } from '../../layout/nav-model';
import { Shell } from '../../layout/shell';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { AssessmentFeatures } from '../assessments/assessments-common';
import { ControlFeatures } from '../hr-control/control-features';
import { HrRequestsFeatures } from '../hr-requests/hr-requests-features';
import { ManagerInbox, ManagerScope } from '../manager/manager-common';
import { OffboardingFeatures } from '../onboarding/offboarding/offboarding-features';
import { OnboardingFeatures } from '../onboarding/onboarding-features';
import { PsychFeatures } from '../psych/psych-features';
import { HrEventsFeatures } from './hr-events-features';

describe('Меню: «Кадрові події»', () => {
  function setup(perms: string[], on = true, assessments = { on: false, own: false }) {
    TestBed.resetTestingModule();
    const flag = (v: boolean) => ({ moduleOn: () => v, accessOn: () => v, cabinetOn: () => v, proposalsOn: () => false, hasMentees: () => false, hasMyExit: () => false, intentOn: () => false, load: () => Promise.resolve() });
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]), provideTestI18n(), provideFakeAuth(perms),
        { provide: HrEventsFeatures, useValue: flag(on) }, { provide: OnboardingFeatures, useValue: flag(false) }, { provide: OffboardingFeatures, useValue: flag(false) },
        { provide: HrRequestsFeatures, useValue: flag(false) }, { provide: ControlFeatures, useValue: flag(false) },
        { provide: AssessmentFeatures, useValue: { moduleOn: () => assessments.on, hasOwn: () => assessments.own, load: () => Promise.resolve() } },
        { provide: PsychFeatures, useValue: { selfBookingOn: () => false, workspaceOn: () => false, statsOn: () => false, materialsOn: () => false, load: () => Promise.resolve(), clear: () => undefined } },
        { provide: ManagerScope, useValue: { off: () => true, load: () => Promise.resolve() } },
        { provide: ManagerInbox, useValue: { total: signal(0), off: signal(true), refresh: () => Promise.resolve() } },
        { provide: NotificationsStore, useValue: { items: signal([]), unreadCount: signal(0), start: () => undefined, markRead: () => undefined, markAllRead: () => undefined, refresh: () => undefined } },
        { provide: RealtimeService, useValue: { start: () => undefined } }, { provide: AiAvailability, useValue: { load: () => Promise.resolve() } },
      ],
    });
    const fixture = TestBed.createComponent(Shell);
    return fixture;
  }
  const link = (f: ReturnType<typeof setup>) => (f.nativeElement as HTMLElement).querySelector('a[href="/hr-events"]');

  it('пункт є лише з правом читання журналу й увімкненим модулем', async () => {
    const withRead = setup(['hradmin.hr-event.read']);
    await withRead.whenStable();
    expect(link(withRead)).not.toBeNull();
    const none = setup(['hradmin.request.read']);
    await none.whenStable();
    expect(link(none)).toBeNull();
    const off = setup(['hradmin.hr-event.read'], false);
    await off.whenStable();
    expect(link(off)).toBeNull();
  });

  it('ІТ бачить «Зміна доступів» і «Журнал змін», решта — ні', async () => {
    const hrefs = async (perms: string[], on = true) => {
      const f = setup(perms, on);
      await f.whenStable();
      const links = TestBed.inject(NavModel).items().map((i) => i.link);
      return ['/hr-events/access', '/admin/audit'].filter((h) => links.includes(h));
    };
    expect(await hrefs(['access.assignment.write', 'audit.read.all'])).toEqual(['/hr-events/access', '/admin/audit']);
    expect(await hrefs(['access.assignment.write', 'audit.read.all'], false)).toEqual(['/admin/audit']);
    expect(await hrefs(['hradmin.hr-event.read'])).toEqual([]);
  });

  it('оцінка 360: HR і керівник бачать свої пункти за тоглом, «Оцінювання» — кожен, у кого є анкети', async () => {
    const hrefs = async (perms: string[], state: { on: boolean; own: boolean }) => {
      const f = setup(perms, true, state);
      await f.whenStable();
      return [...(f.nativeElement as HTMLElement).querySelectorAll('a')].map((a) => a.getAttribute('href')).filter((h) => h?.includes('assessments'));
    };
    expect(await hrefs(['development.assessment.manage'], { on: true, own: false })).toEqual(['/development/assessments']);
    expect(await hrefs(['development.assessment.read'], { on: true, own: true })).toEqual(['/me/assessments', '/development/assessments/team']);
    expect(await hrefs([], { on: true, own: false })).toEqual([]);
    expect(await hrefs(['development.assessment.manage', 'development.assessment.read'], { on: false, own: false })).toEqual([]);
  });
});
