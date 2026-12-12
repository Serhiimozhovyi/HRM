import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { AiAvailability } from '../../core/ai/ai-availability.service';
import { RealtimeService } from '../../core/realtime/realtime.service';
import { NotificationsStore } from '../../core/notifications/notifications.store';
import { Shell } from '../../layout/shell';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { ControlFeatures } from '../hr-control/control-features';
import { HrRequestsFeatures } from '../hr-requests/hr-requests-features';
import { ManagerInbox, ManagerScope } from '../manager/manager-common';
import { OffboardingFeatures } from '../onboarding/offboarding/offboarding-features';
import { OnboardingFeatures } from '../onboarding/onboarding-features';
import { PsychFeatures } from '../psych/psych-features';
import { HrEventsFeatures } from './hr-events-features';

describe('Меню: «Кадрові події»', () => {
  function setup(perms: string[], on = true) {
    TestBed.resetTestingModule();
    const flag = (v: boolean) => ({ moduleOn: () => v, cabinetOn: () => v, hasMentees: () => false, hasMyExit: () => false, load: () => Promise.resolve() });
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]), provideTestI18n(), provideFakeAuth(perms),
        { provide: HrEventsFeatures, useValue: flag(on) }, { provide: OnboardingFeatures, useValue: flag(false) }, { provide: OffboardingFeatures, useValue: flag(false) },
        { provide: HrRequestsFeatures, useValue: flag(false) }, { provide: ControlFeatures, useValue: flag(false) },
        { provide: PsychFeatures, useValue: { selfBookingOn: () => false, workspaceOn: () => false, statsOn: () => false, load: () => Promise.resolve(), clear: () => undefined } },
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
});
