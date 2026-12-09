import { ChangeDetectionStrategy, Component, OnDestroy, inject, output, signal } from '@angular/core';
import { Router } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { CreateConsultationRequest, EmployeeHitDto, PsychologyService } from 'api';
import { UiButton, UiDialog, UiFormField } from 'ui';
import { Subject, Subscription, debounceTime, distinctUntilChanged, of, switchMap } from 'rxjs';
import { FORMATS, PSYCH_STYLES, trimOrNull } from './psych-common';

/** Звернення без запису: пошук працівника в Org (від 3 символів) або ручне введення ПІБ, підприємства й посади. */
@Component({
  selector: 'app-new-consultation-dialog',
  imports: [TranslocoPipe, UiDialog, UiButton, UiFormField],
  template: `
    <ui-dialog [title]="'psych.consultations.new' | transloco" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      <div class="row" role="tablist">
        <button uiButton size="sm" type="button" [variant]="manual() ? 'ghost' : 'secondary'" (click)="manual.set(false)" data-test="tab-org">{{ 'psych.new.org' | transloco }}</button>
        <button uiButton size="sm" type="button" [variant]="manual() ? 'secondary' : 'ghost'" (click)="manual.set(true)" data-test="tab-manual">{{ 'psych.new.manual' | transloco }}</button>
      </div>
      @if (!manual()) {
        <ui-form-field #q [label]="'psych.new.search' | transloco" [hint]="'psych.new.searchHint' | transloco">
          <input [id]="q.controlId" type="search" autocomplete="off" (input)="query.next($any($event.target).value)" data-test="org-search" />
        </ui-form-field>
        @if (hits().length) {
          <ul class="list">
            @for (h of hits(); track h.personId) {
              <li><button type="button" class="hit" (click)="picked.set(h)" [class.on]="picked()?.personId === h.personId" data-test="org-hit">
                <strong>{{ h.fullName }}</strong>
                <span class="ui-mute small">{{ h.enterprise }}@if (h.position) { · {{ h.position }} }</span></button></li>
            }
          </ul>
        } @else if (asked()) { <span class="ui-mute small" data-test="org-none">{{ 'psych.new.none' | transloco }}</span> }
      } @else {
        <ui-form-field #n [label]="'psych.new.fullName' | transloco" [required]="true">
          <input [id]="n.controlId" maxlength="200" [value]="name()" (input)="name.set($any($event.target).value)" data-test="manual-name" />
        </ui-form-field>
        <ui-form-field #e [label]="'psych.new.enterprise' | transloco"><input [id]="e.controlId" maxlength="200" (input)="enterprise.set($any($event.target).value)" data-test="manual-enterprise" /></ui-form-field>
        <ui-form-field #p [label]="'psych.new.position' | transloco"><input [id]="p.controlId" maxlength="200" (input)="position.set($any($event.target).value)" data-test="manual-position" /></ui-form-field>
        <ui-form-field #c [label]="'psych.card.category' | transloco">
          <select [id]="c.controlId" (change)="category.set($any($event.target).value)" data-test="manual-category">
            <option value="employee">{{ 'psych.category.employee' | transloco }}</option>
            <option value="veteran">{{ 'psych.category.veteran' | transloco }}</option>
          </select>
        </ui-form-field>
      }
      <ui-form-field #f [label]="'psych.card.format' | transloco">
        <select [id]="f.controlId" (change)="format.set($any($event.target).value)" data-test="new-format">
          @for (x of formats; track x) { <option [value]="x">{{ 'psych.format.' + x | transloco }}</option> }
        </select>
      </ui-form-field>
      <ng-container uiDialogActions>
        <button uiButton type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
        <button uiButton variant="primary" type="button" [disabled]="!ready() || saving()" (click)="create()" data-test="new-create">{{ 'psych.new.create' | transloco }}</button>
      </ng-container>
    </ui-dialog>
  `,
  styles: `${PSYCH_STYLES} .hit { width: 100%; text-align: left; border: 0; background: none; cursor: pointer; display: flex; flex-direction: column; font: 13px var(--ui-sans); } .hit.on strong { color: var(--ui-acc); }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class NewConsultationDialog implements OnDestroy {
  readonly closed = output<void>();
  private readonly api = inject(PsychologyService);
  private readonly router = inject(Router);

  protected readonly formats = FORMATS;
  protected readonly manual = signal(false);
  protected readonly hits = signal<EmployeeHitDto[]>([]);
  protected readonly picked = signal<EmployeeHitDto | null>(null);
  protected readonly asked = signal(false);
  protected readonly name = signal('');
  protected readonly enterprise = signal('');
  protected readonly position = signal('');
  protected readonly category = signal('employee');
  protected readonly format = signal('in_person');
  protected readonly saving = signal(false);
  protected readonly query = new Subject<string>();
  private readonly sub: Subscription = this.query.pipe(
    debounceTime(300), distinctUntilChanged(),
    switchMap((q) => { const t = q.trim(); if (t.length < 3) { this.asked.set(false); return of([] as EmployeeHitDto[]); } this.asked.set(true); return this.api.searchPsychOrgEmployees({ q: t }); }),
  ).subscribe((h) => { this.hits.set(h); this.picked.set(null); });

  ngOnDestroy(): void { this.sub.unsubscribe(); }

  protected ready(): boolean { return this.manual() ? this.name().trim().length > 0 : this.picked() !== null; }

  protected create(): void {
    if (!this.ready()) return;
    this.saving.set(true);
    const body: CreateConsultationRequest = { bookingId: null, clientId: null, personId: null, manualClient: null, startsAt: null, format: this.format() };
    if (this.manual()) {
      body.manualClient = {
        fullName: this.name().trim(), enterprise: trimOrNull(this.enterprise()), enterpriseId: null, department: null,
        position: trimOrNull(this.position()), category: this.category(),
      };
    } else body.personId = this.picked()!.personId;
    this.api.createPsychConsultation({ body }).subscribe({
      next: (c) => { this.closed.emit(); void this.router.navigate(['/psych/consultations', c.id]); },
      error: () => this.saving.set(false),
    });
  }
}
