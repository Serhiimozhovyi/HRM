import { TestBed } from '@angular/core/testing';
import { provideTestI18n } from '../../../testing/test-providers';
import { SlaBadge, overdueDays, slaState } from './sla';

const NOW = Date.parse('2026-12-09T12:00:00Z');
const h = (n: number) => new Date(NOW + n * 3600_000).toISOString();

describe('slaState', () => {
  it('прострочено, коли термін минув або бекенд позначив isOverdue', () => {
    expect(slaState(h(-1), false, 'active', NOW)).toBe('overdue');
    expect(slaState(h(48), true, 'active', NOW)).toBe('overdue');
  });
  it('скоро, коли до терміну не більше доби', () => {
    expect(slaState(h(5), false, 'active', NOW)).toBe('soon');
    expect(slaState(h(24), false, 'active', NOW)).toBe('soon');
  });
  it('ok, коли до терміну понад добу', () => {
    expect(slaState(h(25), false, 'active', NOW)).toBe('ok');
  });
  it('none для закритих заявок і без терміну', () => {
    expect(slaState(h(-100), true, 'hired', NOW)).toBe('none');
    expect(slaState(null, false, 'active', NOW)).toBe('none');
  });
  it('рахує дні прострочення, мінімум 1', () => {
    expect(overdueDays(h(-1), NOW)).toBe(1);
    expect(overdueDays(h(-49), NOW)).toBe(3);
  });
});

describe('SlaBadge', () => {
  function render(slaDueAt: string, isOverdue = false) {
    TestBed.configureTestingModule({ providers: [provideTestI18n()] });
    const f = TestBed.createComponent(SlaBadge);
    f.componentRef.setInput('slaDueAt', slaDueAt);
    f.componentRef.setInput('isOverdue', isOverdue);
    f.componentRef.setInput('now', NOW);
    return f;
  }

  it('показує червоний бейдж для простроченого', async () => {
    const f = render(h(-30));
    await f.whenStable();
    const el: HTMLElement = f.nativeElement;
    expect(el.querySelector('ui-status-badge')?.className).toContain('tone-bad');
    expect(el.textContent).toContain('Прострочено 2 д');
  });

  it('показує бурштиновий бейдж, коли термін підходить', async () => {
    const f = render(h(6));
    await f.whenStable();
    expect((f.nativeElement as HTMLElement).querySelector('ui-status-badge')?.className).toContain('tone-warn');
  });

  it('нічого не показує, коли часу вдосталь', async () => {
    const f = render(h(72));
    await f.whenStable();
    expect((f.nativeElement as HTMLElement).querySelector('ui-status-badge')).toBeNull();
  });
});
