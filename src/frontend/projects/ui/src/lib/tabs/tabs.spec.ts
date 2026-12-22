import { TestBed } from '@angular/core/testing';
import { UiTabs } from './tabs';

describe('UiTabs', () => {
  it('стрілки й End перемикають вкладки по колу, у порядку Tab лише обрана', async () => {
    const f = TestBed.createComponent(UiTabs);
    f.componentRef.setInput('tabs', [{ key: 'a', label: 'А' }, { key: 'b', label: 'Б', count: 2 }, { key: 'c', label: 'В' }]);
    f.componentRef.setInput('selected', 'a');
    const picked: string[] = [];
    f.componentInstance.selectedChange.subscribe((k) => { picked.push(k); f.componentRef.setInput('selected', k); });
    await f.whenStable();
    const el = f.nativeElement as HTMLElement;
    for (const key of ['ArrowRight', 'End', 'ArrowRight', 'ArrowLeft']) { el.querySelector('[aria-selected=true]')!.dispatchEvent(new KeyboardEvent('keydown', { key })); await f.whenStable(); }
    expect(picked).toEqual(['b', 'c', 'a', 'c']);
    expect([...el.querySelectorAll('[role=tab]')].map((t) => t.getAttribute('tabindex'))).toEqual(['-1', '-1', '0']);
  });
});
