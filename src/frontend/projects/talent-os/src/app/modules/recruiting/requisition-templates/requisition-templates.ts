import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { RecruitingService, RequisitionTemplateDto } from 'api';
import { UiButton, UiEmptyState, UiFormField, UiPageHeader, UiToastService } from 'ui';
import { RequisitionContentForm, buildFields, contentForm, fillContent, readFields } from '../requisition-content/requisition-content';

/** Шаблони заявок на підбір (БВ-2): список і форма; зберігає HR-адміністратор з доступом до всіх підрозділів. */
@Component({
  selector: 'app-requisition-templates',
  imports: [ReactiveFormsModule, TranslocoPipe, UiPageHeader, UiButton, UiFormField, UiEmptyState, RequisitionContentForm],
  template: `
    <ui-page-header [title]="'requisitions.templates.title' | transloco" [subtitle]="'requisitions.templates.subtitle' | transloco"
      [crumbs]="'requisitions.title' | transloco">
      <button uiButton variant="primary" type="button" (click)="open(null)" data-test="create">{{ 'requisitions.templates.create' | transloco }}</button>
    </ui-page-header>
    <div class="layout">
      <ul class="list" [attr.aria-label]="'requisitions.templates.title' | transloco">
        @for (t of items(); track t.id) {
          <li><button type="button" [attr.aria-current]="current()?.id === t.id" (click)="open(t)">
            {{ t.name }}@if (!t.isActive) { <span class="ui-mute">{{ 'requisitions.templates.inactive' | transloco }}</span> }
          </button></li>
        } @empty {
          @if (loaded()) { <ui-empty-state [title]="'requisitions.templates.empty' | transloco" [description]="'requisitions.templates.emptyText' | transloco" /> }
        }
      </ul>
      @if (editing()) {
        <form class="form" (submit)="$event.preventDefault(); save()" novalidate>
          <h2>{{ (current() ? 'requisitions.templates.editTitle' : 'requisitions.templates.create') | transloco }}</h2>
          <ui-form-field #nm [label]="'requisitions.templates.name' | transloco" [required]="true"
            [error]="name.touched && name.invalid ? ('requisitions.form.required' | transloco) : ''">
            <input [id]="nm.controlId" type="text" maxlength="200" [formControl]="name" data-test="name" />
          </ui-form-field>
          <label class="check"><input type="checkbox" [formControl]="active" />{{ 'requisitions.templates.active' | transloco }}</label>
          <app-requisition-content [form]="content" [template]="true" />
          <div class="actions">
            <button uiButton variant="primary" type="submit" [disabled]="saving()">{{ 'app.save' | transloco }}</button>
            <button uiButton variant="ghost" type="button" (click)="editing.set(false)">{{ 'app.cancel' | transloco }}</button>
          </div>
        </form>
      }
    </div>
  `,
  styles: `
    .layout { display: grid; grid-template-columns: 280px minmax(0, 640px); gap: 24px; align-items: start; }
    .list { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 2px; }
    .list button { width: 100%; text-align: left; border: 0; background: none; padding: 8px 10px; border-radius: var(--ui-r-1); cursor: pointer;
      font: inherit; font-size: 13px; color: inherit; display: flex; justify-content: space-between; gap: 8px; }
    .list button:hover { background: var(--ui-hover); }
    .list button[aria-current='true'] { background: var(--ui-bg-2); font-weight: 600; }
    .form { display: flex; flex-direction: column; gap: 16px; }
    h2 { font-size: 15px; margin: 0; }
    .check, .actions { display: flex; gap: 8px; align-items: center; font-size: 13px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequisitionTemplates implements OnInit {
  private readonly api = inject(RecruitingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly items = signal<RequisitionTemplateDto[]>([]);
  protected readonly loaded = signal(false);
  protected readonly current = signal<RequisitionTemplateDto | null>(null);
  protected readonly editing = signal(false);
  protected readonly saving = signal(false);
  protected readonly content = contentForm(false);
  protected readonly name = new FormControl('', { nonNullable: true, validators: [Validators.required, Validators.pattern(/\S/)] });
  protected readonly active = new FormControl(true, { nonNullable: true });

  ngOnInit(): void {
    this.load();
  }

  private load(): void {
    this.api.listRequisitionTemplates({ includeInactive: true }).subscribe((t) => { this.items.set(t); this.loaded.set(true); });
  }

  protected open(t: RequisitionTemplateDto | null): void {
    this.current.set(t);
    this.name.reset(t?.name ?? '');
    this.active.reset(t?.isActive ?? true);
    fillContent(this.content, readFields(t?.fields));
    this.content.markAsUntouched();
    this.editing.set(true);
  }

  protected save(): void {
    this.name.markAsTouched();
    this.content.markAllAsTouched();
    if (this.name.invalid || this.content.invalid || this.saving()) return;
    this.saving.set(true);
    const current = this.current();
    const body = { name: this.name.value.trim(), isActive: this.active.value, fields: buildFields(this.content.getRawValue(), current?.fields) };
    const call = current ? this.api.updateRequisitionTemplate({ id: current.id, body }) : this.api.createRequisitionTemplate({ body });
    call.subscribe({
      next: (t) => {
        this.toast.success(this.i18n.translate('requisitions.templates.saved'));
        this.saving.set(false);
        this.current.set(t);
        this.load();
      },
      error: () => this.saving.set(false),
    });
  }
}
