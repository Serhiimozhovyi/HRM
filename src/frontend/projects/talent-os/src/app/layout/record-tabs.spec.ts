import type { RecordTab } from './workspace';
import { visibleTabs } from './record-tabs';

const tabs = Array.from({ length: 8 }, (_, i): RecordTab => ({ path: `/p/${i}`, url: `/p/${i}`, title: `Картка ${i}`, icon: 'users' }));

describe('visibleTabs', () => {
  it('усі вміщаються чи ширину ще не виміряно — показано всі', () => {
    expect(visibleTabs(tabs, '/p/0', 0)).toHaveLength(8);
    expect(visibleTabs(tabs.slice(0, 3), '/p/0', 400)).toHaveLength(3);
  });

  it('решта — у «Ще N», а відкрита картка видима завжди', () => {
    expect(visibleTabs(tabs, '/p/1', 600).map((t) => t.path)).toEqual(['/p/0', '/p/1', '/p/2', '/p/3']);
    expect(visibleTabs(tabs, '/p/7', 600).map((t) => t.path)).toEqual(['/p/0', '/p/1', '/p/2', '/p/7']);
    expect(visibleTabs(tabs, '/p/7', 100).map((t) => t.path)).toEqual(['/p/7']);
  });
});
