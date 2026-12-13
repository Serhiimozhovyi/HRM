import { ChangeDetectionStrategy, Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { currentQuery, listRoutes, openList } from '../../testing/list-harness';
import { ListMemory, ListState, listState } from './list-state';

@Component({
  selector: 'app-probe',
  template: `<table><tbody>@for (r of rows(); track r) { <tr tabindex="0" [attr.data-row]="r" (click)="open(r)">{{ r }}</tr> }</tbody></table>`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
class Probe {
  readonly ls: ListState = listState('probe', { status: 'live' });
  readonly rows = signal<string[]>([]);
  constructor() { this.rows.set(['a', 'b', 'c']); }
  open(r: string): void { this.ls.opened(r); }
  done(): boolean { return this.ls.pageLoaded(true, false); }
}

describe('ListState', () => {
  beforeEach(() => TestBed.configureTestingModule({ providers: [provideRouter(listRoutes('probe', Probe))] }));

  it('читає значення з адреси, підставляє значення за замовчуванням і не плутає булеві', async () => {
    const { cmp } = await openList('/probe?kind=hire&mine=1', Probe);
    expect(cmp.ls.v('kind')).toBe('hire');
    expect(cmp.ls.v('status')).toBe('live');
    expect(cmp.ls.flag('mine')).toBe(true);
    expect(cmp.ls.v('absent')).toBe('');
  });

  it('set пише параметри в адресу без історії, прибирає порожні й значення за замовчуванням', async () => {
    const h = await openList('/probe', Probe);
    h.cmp.ls.set({ kind: 'hire', status: 'done', mine: true });
    await h.harness.fixture.whenStable();
    expect(currentQuery(h.router).get('kind')).toBe('hire');
    expect(currentQuery(h.router).get('status')).toBe('done');
    expect(currentQuery(h.router).get('mine')).toBe('1');
    h.cmp.ls.set({ kind: '', status: 'live', mine: false });
    await h.harness.fixture.whenStable();
    expect(h.router.url).toBe('/probe');
  });

  it('стан у адресі переживає перестворення списку', async () => {
    const h = await openList('/probe', Probe);
    h.cmp.ls.set({ kind: 'hire' });
    await h.harness.fixture.whenStable();
    const url = h.router.url;
    const again = await h.reopen('/probe?other=1');
    expect(again.ls.v('kind')).toBe('');
    const restored = await h.reopen(url);
    expect(restored.ls.v('kind')).toBe('hire');
  });

  it('pageLoaded: дочитує сторінки до pg з адреси, потім записує pg; зміна фільтра скидає pg', async () => {
    const h = await openList('/probe?pg=3', Probe);
    expect(h.cmp.ls.pageLoaded(true, true)).toBe(true);
    expect(h.cmp.ls.pageLoaded(false, true)).toBe(true);
    expect(h.cmp.ls.pageLoaded(false, true)).toBe(false);
    h.cmp.ls.set({ kind: 'x' });
    await h.harness.fixture.whenStable();
    expect(currentQuery(h.router).has('pg')).toBe(false);
    expect(h.cmp.ls.pageLoaded(true, true)).toBe(false);
    expect(h.cmp.ls.pageLoaded(false, true)).toBe(false);
    await h.harness.fixture.whenStable();
    expect(currentQuery(h.router).get('pg')).toBe('2');
  });

  it('pageLoaded не чекає сторінок, яких немає (hasMore = false)', async () => {
    const h = await openList('/probe?pg=5', Probe);
    expect(h.cmp.ls.pageLoaded(true, false)).toBe(false);
  });

  it('фокус повертається на рядок, який відкривали, лише за того самого стану адреси', async () => {
    const h = await openList('/probe?kind=hire', Probe);
    h.cmp.open('b');
    const other = await h.reopen('/probe?kind=transfer');
    other.done();
    await h.harness.fixture.whenStable();
    expect(document.activeElement?.getAttribute('data-row')).not.toBe('b');
    const back = await h.reopen('/probe?kind=hire');
    back.done();
    await h.harness.fixture.whenStable();
    expect(document.activeElement?.getAttribute('data-row')).toBe('b');
    // видається один раз
    (document.activeElement as HTMLElement).blur();
    const third = await h.reopen('/probe?kind=hire');
    third.done();
    await h.harness.fixture.whenStable();
    expect(document.activeElement?.getAttribute('data-row')).not.toBe('b');
  });

  it('ListMemory.params віддає запам\'ятований стан для хлібних крихт (без peek)', async () => {
    const h = await openList('/probe?kind=hire&peek=z', Probe);
    h.cmp.open('a');
    expect(TestBed.inject(ListMemory).params('probe')).toEqual({ kind: 'hire' });
    expect(h.cmp.ls.crumb()).toEqual({ kind: 'hire' });
    expect(TestBed.inject(ListMemory).params('nothing')).toEqual({});
  });
});
