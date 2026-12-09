import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { UiCell, UiDataTable } from './data-table';

@Component({
  imports: [UiDataTable, UiCell],
  template: `
    <ui-data-table caption="Тест" [columns]="cols" [rows]="rows" [hasMore]="true" (loadMore)="more = more + 1">
      <ng-template uiCell="b" let-row><b>{{ $any(row).b }}!</b></ng-template>
    </ui-data-table>
  `,
})
class Host {
  cols = [{ key: 'a', header: 'А' }, { key: 'b', header: 'Б' }];
  rows = [{ a: 1, b: 'x' }, { a: 2, b: 'y' }];
  more = 0;
}

describe('UiDataTable', () => {
  it('рендерить колонки, шаблони комірок і подію loadMore', async () => {
    const fixture = TestBed.createComponent(Host);
    await fixture.whenStable();
    const el: HTMLElement = fixture.nativeElement;
    expect(el.querySelectorAll('th').length).toBe(2);
    expect(el.querySelectorAll('tbody tr').length).toBe(2);
    expect(el.querySelector('tbody b')?.textContent).toBe('x!');
    (el.querySelector('.more-btn') as HTMLButtonElement).click();
    expect(fixture.componentInstance.more).toBe(1);
  });
});
