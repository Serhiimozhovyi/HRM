import { ChangeDetectionStrategy, Component, computed, inject, output } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiDialog } from 'ui';
import { GO_KEYS, NavModel } from './nav-model';

/** Довідка з клавіш (?): переходи лише до розділів, які є в меню користувача. */
@Component({
  selector: 'app-shortcuts-help',
  imports: [UiDialog, TranslocoPipe],
  template: `
    <ui-dialog [title]="'shortcuts.title' | transloco" (closed)="closed.emit()">
      <div class="cols" data-test="shortcuts">
        @for (s of sections(); track s.title) {
          <section>
            <h3>{{ s.title | transloco }}</h3>
            <dl>
              @for (r of s.rows; track r.label) {
                <div><dt>{{ r.literal ? r.label : (r.label | transloco) }}</dt><dd>@for (k of r.keys; track $index) { <kbd class="ui-kbd">{{ k }}</kbd> }</dd></div>
              }
            </dl>
          </section>
        }
      </div>
    </ui-dialog>
  `,
  styles: `
    .cols { display: grid; grid-template-columns: 1fr 1fr; gap: 8px 32px; font-size: 13px; }
    h3 { font-size: 13px; font-weight: 600; margin-bottom: 6px; }
    dl { margin: 0; display: flex; flex-direction: column; gap: 6px; }
    dl div { display: flex; justify-content: space-between; align-items: center; gap: 12px; }
    dt { color: var(--ui-ink-2); } dd { margin: 0; display: flex; gap: 3px; flex: none; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ShortcutsHelp {
  private readonly nav = inject(NavModel);
  readonly closed = output<void>();

  protected readonly sections = computed(() => {
    const row = (label: string, ...keys: string[]) => ({ label, keys, literal: false });
    return [
      {
        title: 'shortcuts.general', rows: [
          row('shortcuts.search', 'Ctrl', 'K'), row('shortcuts.searchSlash', '/'),
          ...(this.nav.create().length ? [row('shortcuts.create', 'C')] : []),
          row('shortcuts.menu', '['), row('shortcuts.help', '?'),
          row('shortcuts.peekNext', 'J'), row('shortcuts.peekPrev', 'K'), row('shortcuts.close', 'Esc'),
        ],
      },
      {
        title: 'shortcuts.go',
        rows: this.nav.items().filter((i) => i.key && GO_KEYS[i.key]).map((i) => ({ label: i.label, keys: ['G', GO_KEYS[i.key!].slice(3)], literal: true })),
      },
    ];
  });
}
