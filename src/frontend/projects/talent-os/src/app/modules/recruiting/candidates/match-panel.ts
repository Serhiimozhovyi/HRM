import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { CandidateMatchDto } from 'api';
import { UiButton, UiIcon } from 'ui';

/** Панель збігів перед збереженням (БВ-9): «Це той самий» або «Новий кандидат». */
@Component({
  selector: 'app-match-panel',
  imports: [TranslocoPipe, UiButton, UiIcon],
  template: `
    <section class="panel" role="region" [attr.aria-label]="'match.title' | transloco" data-test="match-panel">
      <h2><ui-icon name="alert" /> {{ 'match.title' | transloco }}</h2>
      <p class="ui-mute">{{ 'match.text' | transloco }}</p>
      <ul>
        @for (m of matches(); track m.id) {
          <li data-test="match">
            <div class="who">
              <strong>{{ m.fullName }}</strong>
              <span class="ui-mute">{{ m.email }} {{ m.phones.join(', ') }}</span>
              <span class="reasons">
                @for (r of m.reasons; track r) { <span class="chip">{{ 'match.reasons.' + r | transloco }}</span> }
              </span>
            </div>
            <button uiButton type="button" (click)="useExisting.emit(m)" data-test="use-existing">{{ 'match.same' | transloco }}</button>
          </li>
        }
      </ul>
      <div class="foot">
        <button uiButton variant="secondary" type="button" (click)="createNew.emit()" data-test="create-new">{{ 'match.new' | transloco }}</button>
      </div>
    </section>
  `,
  styles: `
    .panel { border: 1px solid var(--ui-warn); background: var(--ui-warn-2); border-radius: var(--ui-r-2); padding: 14px 16px; display: flex; flex-direction: column; gap: 10px; max-width: 640px; }
    h2 { font-size: 14px; display: flex; gap: 6px; align-items: center; color: var(--ui-warn); }
    ul { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 8px; }
    li { display: flex; align-items: center; gap: 12px; background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 8px 12px; }
    .who { flex: 1; display: flex; flex-direction: column; gap: 2px; font-size: 13px; }
    .chip { font-size: 11px; background: var(--ui-bg-3); border-radius: 999px; padding: 1px 8px; margin-right: 4px; }
    .foot { display: flex; justify-content: flex-end; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MatchPanel {
  readonly matches = input.required<CandidateMatchDto[]>();
  readonly useExisting = output<CandidateMatchDto>();
  readonly createNew = output<void>();
}
