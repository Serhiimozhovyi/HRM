import { TestBed } from '@angular/core/testing';
import { SEARCH_DELAY, SearchField } from './search-field';

describe('SearchField', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  function setup() {
    const f = TestBed.createComponent(SearchField);
    f.componentRef.setInput('label', 'Знайти');
    f.detectChanges();
    const out: string[] = [];
    f.componentInstance.searched.subscribe((v) => out.push(v));
    const input = (f.nativeElement as HTMLElement).querySelector('input')!;
    const type = (v: string) => { input.value = v; input.dispatchEvent(new Event('input')); };
    return { f, out, input, type };
  }

  it('шукає один раз після паузи, а не на кожну літеру', () => {
    const { out, type } = setup();
    type('Ко'); type('Кова'); type(' Коваль ');
    expect(out).toEqual([]);
    vi.advanceTimersByTime(SEARCH_DELAY);
    expect(out).toEqual(['Коваль']);
  });

  it('Enter шукає одразу й не дублює запит після паузи', () => {
    const { out, input, type } = setup();
    type('Коваль');
    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
    vi.advanceTimersByTime(SEARCH_DELAY * 2);
    expect(out).toEqual(['Коваль']);
  });

  it('після виходу зі сторінки запит не йде', () => {
    const { f, out, type } = setup();
    type('Коваль');
    f.destroy();
    vi.advanceTimersByTime(SEARCH_DELAY);
    expect(out).toEqual([]);
  });
});
