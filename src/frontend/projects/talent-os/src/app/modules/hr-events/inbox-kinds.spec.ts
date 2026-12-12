import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { HrEventsService } from 'api';
import { of } from 'rxjs';
import { routes } from '../../app.routes';
import { inboxItem } from '../../../testing/manager-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { InboxRoutes } from '../home/inbox-routes';
import { InboxItems } from '../manager/manager-tables';
import { HrEventsFeatures } from './hr-events-features';

const KINDS = ['hr-events.step', 'hr-events.adapter-failed', 'hr-events.mismatch'];

describe('Вхідні: кадрові події (F-606)', () => {
  function setup() {
    TestBed.configureTestingModule({
      providers: [provideRouter(routes), provideTestI18n(), provideFakeAuth(['hradmin.hr-event.read']), { provide: HrEventsService, useValue: { getHrEventsSummary: () => of({}) } }],
    });
  }

  it('усі три види пунктів ведуть у /hr-events/{id}, а не «Розділ ще не відкрито»', async () => {
    setup();
    const fixture = TestBed.createComponent(InboxItems);
    fixture.componentRef.setInput('items', KINDS.map((kind, i) => inboxItem({ key: `k${i}`, kind, module: 'HrAdmin', title: `Крок: HE-00012${i}`, link: `/hr-events/e${i}` })));
    await fixture.whenStable();
    const rows = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('[data-test="inbox-item"]'));
    expect(rows.length).toBe(3);
    rows.forEach((r, i) => {
      expect(r.querySelector('[data-test="inbox-open"]')?.getAttribute('href')).toBe(`/hr-events/e${i}`);
      expect(r.querySelector('[data-test="inbox-section-closed"]')).toBeNull();
      expect(r.textContent).toContain('Кадрові події');
    });
  });

  it('модуль вимкнено тоглом (404) — пункт лишається, але переходу немає: «Розділ вимкнено»', () => {
    setup();
    const target = TestBed.inject(InboxRoutes);
    expect(target.resolve('/hr-events/e1')).toEqual({ state: 'open', url: '/hr-events/e1' });
    TestBed.inject(HrEventsFeatures).markOff();
    expect(target.resolve('/hr-events/e1')).toEqual({ state: 'off' });
  });
});
