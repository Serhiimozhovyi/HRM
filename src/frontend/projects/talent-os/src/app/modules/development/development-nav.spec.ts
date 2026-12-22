import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { DevelopmentNav } from './development-nav';

function links(perms: string[]): (string | null)[] {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(perms)] });
  const f = TestBed.createComponent(DevelopmentNav);
  f.detectChanges();
  return Array.from((f.nativeElement as HTMLElement).querySelectorAll('a')).map((a) => a.getAttribute('href'));
}

describe('DevelopmentNav', () => {
  it('показує лише розділи, доступні за правами', () => {
    expect(links(['development.events.read', 'development.events.report'])).toEqual(
      ['/development/events', '/development/needs', '/development/dashboard', '/development/reports']);
  });

  it('один доступний розділ — вкладок немає', () => {
    expect(links(['development.events.read'])).toEqual([]);
  });
});
