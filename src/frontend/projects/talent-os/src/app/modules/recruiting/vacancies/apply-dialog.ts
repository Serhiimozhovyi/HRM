import { ChangeDetectionStrategy, Component, inject, input, output, signal } from '@angular/core';
import { FormControl, ReactiveFormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { ApplicationDto, CandidateListItemDto, RecruitingService } from 'api';
import { UiButton, UiDialog, UiFormField } from 'ui';

/** «Додати кандидата на вакансію»: обрати наявного або перейти до створення нового. */
@Component({
  selector: 'app-apply-dialog',
  imports: [ReactiveFormsModule, TranslocoPipe, UiDialog, UiButton, UiFormField],
  template: `
    <ui-dialog [title]="'apply.title' | transloco" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      <ui-form-field #q [label]="'apply.search' | transloco" [hint]="'apply.searchHint' | transloco">
        <input [id]="q.controlId" [formControl]="search" (keydown.enter)="$event.preventDefault(); find()" data-test="apply-search" />
      </ui-form-field>
      <button uiButton type="button" (click)="find()">{{ 'apply.find' | transloco }}</button>

      @if (searched()) {
        @if (results().length === 0) {
          <p class="ui-mute">{{ 'apply.nothing' | transloco }}</p>
        }
        <ul>
          @for (c of results(); track c.id) {
            <li>
              <label>
                <input type="radio" name="cand" [value]="c.id" [checked]="selected() === c.id" (change)="selected.set(c.id)" />
                <span>{{ c.fullName }}</span>
                <span class="ui-mute">{{ c.email }} {{ c.phones.join(', ') }}</span>
              </label>
            </li>
          }
        </ul>
      }
      <label class="check">
        <input type="checkbox" [checked]="sendLetter()" (change)="sendLetter.set(!sendLetter())" />
        {{ 'apply.sendLetter' | transloco }}
      </label>
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="createNew()" data-test="apply-new">{{ 'apply.createNew' | transloco }}</button>
        <button uiButton variant="primary" type="button" [disabled]="!selected() || busy()" (click)="apply()" data-test="apply-confirm">
          {{ 'apply.confirm' | transloco }}
        </button>
      </ng-container>
    </ui-dialog>
  `,
  styles: `
    ul { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 6px; max-height: 220px; overflow: auto; }
    li label { display: flex; gap: 8px; align-items: baseline; font-size: 13px; }
    .check { display: flex; gap: 8px; align-items: center; font-size: 13px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ApplyDialog {
  readonly vacancyId = input.required<string>();
  readonly applied = output<ApplicationDto>();
  readonly closed = output<void>();

  private readonly api = inject(RecruitingService);
  private readonly router = inject(Router);

  protected readonly search = new FormControl('', { nonNullable: true });
  protected readonly results = signal<CandidateListItemDto[]>([]);
  protected readonly searched = signal(false);
  protected readonly selected = signal<string | null>(null);
  protected readonly sendLetter = signal(true);
  protected readonly busy = signal(false);

  protected find(): void {
    this.api.listCandidates({ search: this.search.value.trim() || undefined, limit: 20 }).subscribe((p) => {
      this.results.set(p.items);
      this.searched.set(true);
      this.selected.set(null);
    });
  }

  protected apply(): void {
    const candidateId = this.selected();
    if (!candidateId || this.busy()) return;
    this.busy.set(true);
    this.api.applyCandidate({ id: this.vacancyId(), body: { candidateId, sendLetter: this.sendLetter() } }).subscribe({
      next: (a) => { this.busy.set(false); this.applied.emit(a); },
      error: () => this.busy.set(false),
    });
  }

  protected createNew(): void {
    void this.router.navigate(['/recruiting/candidates/new'], { queryParams: { vacancyId: this.vacancyId() } });
  }
}
