import { ChangeDetectionStrategy, Component, inject, input, output, signal } from '@angular/core';
import { FormControl, ReactiveFormsModule } from '@angular/forms';
import { TranslocoPipe } from '@jsverse/transloco';
import { CandidateDto, CandidateListItemDto, RecruitingService } from 'api';
import { UiButton, UiDialog, UiFormField } from 'ui';

/** «Об'єднати з…»: обрати дублікат, який буде злито в поточного кандидата. */
@Component({
  selector: 'app-merge-dialog',
  imports: [ReactiveFormsModule, TranslocoPipe, UiDialog, UiButton, UiFormField],
  template: `
    <ui-dialog [title]="'merge.title' | transloco" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      <p class="ui-mute">{{ 'merge.text' | transloco: { name: targetName() } }}</p>
      <ui-form-field #q [label]="'merge.search' | transloco">
        <input [id]="q.controlId" [formControl]="search" (keydown.enter)="$event.preventDefault(); find()" data-test="merge-search" />
      </ui-form-field>
      <button uiButton type="button" (click)="find()">{{ 'candidates.find' | transloco }}</button>
      <ul>
        @for (c of results(); track c.id) {
          <li>
            <label>
              <input type="radio" name="src" [checked]="selected() === c.id" (change)="selected.set(c.id)" />
              {{ c.fullName }} <span class="ui-mute">{{ c.email }} {{ c.phones.join(', ') }}</span>
            </label>
          </li>
        }
      </ul>
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
        <button uiButton variant="danger" type="button" [disabled]="!selected() || busy()" (click)="merge()" data-test="merge-confirm">
          {{ 'merge.confirm' | transloco }}
        </button>
      </ng-container>
    </ui-dialog>
  `,
  styles: `ul { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 6px; font-size: 13px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MergeDialog {
  readonly targetId = input.required<string>();
  readonly targetName = input.required<string>();
  readonly merged = output<CandidateDto>();
  readonly closed = output<void>();

  private readonly api = inject(RecruitingService);
  protected readonly search = new FormControl('', { nonNullable: true });
  protected readonly results = signal<CandidateListItemDto[]>([]);
  protected readonly selected = signal<string | null>(null);
  protected readonly busy = signal(false);

  protected find(): void {
    this.api.listCandidates({ search: this.search.value.trim() || undefined, limit: 20 }).subscribe((p) => {
      this.results.set(p.items.filter((c) => c.id !== this.targetId()));
      this.selected.set(null);
    });
  }

  protected merge(): void {
    const sourceId = this.selected();
    if (!sourceId || this.busy()) return;
    this.busy.set(true);
    this.api.mergeCandidates({ id: this.targetId(), body: { sourceId } }).subscribe({
      next: (c) => { this.busy.set(false); this.merged.emit(c); },
      error: () => this.busy.set(false),
    });
  }
}
