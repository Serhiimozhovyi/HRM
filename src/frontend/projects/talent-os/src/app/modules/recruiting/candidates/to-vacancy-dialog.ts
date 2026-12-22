import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { ApplicationDto, CandidateDto, RecruitingService, VacancyDto } from 'api';
import { UiButton, UiDialog, UiFormField } from 'ui';

/** «Подати на вакансію» з картки кандидата: відкриті вакансії області, на яких його ще немає. */
@Component({
  selector: 'app-to-vacancy-dialog',
  imports: [TranslocoPipe, UiDialog, UiButton, UiFormField],
  template: `
    <ui-dialog [title]="'candidates.toVacancy.title' | transloco: { name: candidate().fullName }" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      @if (vacancies() && free().length === 0) {
        <p class="ui-mute" data-test="to-vacancy-empty">{{ 'candidates.toVacancy.empty' | transloco }}</p>
      } @else {
        <ui-form-field #v [label]="'candidates.toVacancy.vacancy' | transloco">
          <select [id]="v.controlId" (change)="selected.set($any($event.target).value)" data-test="to-vacancy-select">
            <option value="">{{ 'candidates.duplicate.vacancyPlaceholder' | transloco }}</option>
            @for (x of free(); track x.id) { <option [value]="x.id">{{ x.title }}, {{ x.departmentName }}</option> }
          </select>
        </ui-form-field>
        @if (candidate().email) {
          <label class="check"><input type="checkbox" [checked]="sendLetter()" (change)="sendLetter.set(!sendLetter())" data-test="to-vacancy-letter" /> {{ 'apply.sendLetter' | transloco }}</label>
        } @else { <p class="ui-mute small">{{ 'candidates.toVacancy.noEmail' | transloco }}</p> }
      }
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
        <button uiButton variant="primary" type="button" [disabled]="!selected() || busy()" (click)="apply()" data-test="to-vacancy-confirm">{{ 'candidates.toVacancy.confirm' | transloco }}</button>
      </ng-container>
    </ui-dialog>
  `,
  styles: `.check { display: flex; gap: 8px; align-items: center; font-size: 13px; } .small { font-size: 12px; margin: 0; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ToVacancyDialog implements OnInit {
  readonly candidate = input.required<CandidateDto>();
  readonly applied = output<ApplicationDto>();
  readonly closed = output<void>();

  private readonly api = inject(RecruitingService);
  protected readonly vacancies = signal<VacancyDto[] | null>(null);
  protected readonly free = computed(() => {
    const taken = new Set(this.candidate().applications.map((a) => a.vacancyId));
    return (this.vacancies() ?? []).filter((v) => v.status === 'open' && !taken.has(v.id));
  });
  protected readonly selected = signal('');
  protected readonly sendLetter = signal(true);
  protected readonly busy = signal(false);

  ngOnInit(): void { this.api.listVacancies().subscribe((v) => this.vacancies.set(v)); }

  protected apply(): void {
    if (!this.selected() || this.busy()) return;
    this.busy.set(true);
    const c = this.candidate();
    this.api.applyCandidate({ id: this.selected(), body: { candidateId: c.id, sendLetter: !!c.email && this.sendLetter() } }).subscribe({
      next: (a) => { this.busy.set(false); this.applied.emit(a); },
      error: () => this.busy.set(false),
    });
  }
}
