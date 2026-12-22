import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DepartmentDto, OffboardingService, OnboardingService, OrgService, StaffingUnitDto, TemplateDto } from 'api';
import { UiButton, UiFormField, UiIcon, UiPageHeader, UiToastService } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { PERMISSIONS } from '../../../core/permissions';
import { ONBOARDING_STYLES } from '../common';
import { EXIT_ROLES } from '../offboarding/offboarding-common';
import { ItemOptions, ItemRow, TemplateItems, blankItem, onboardingOptions, toInput, toRow } from './template-items';

/** Редактор шаблону: назва, посада й/або підрозділ, пункти (фаза, категорія, виконавець, строк від виходу, погодження). */
@Component({
  selector: 'app-template-edit',
  imports: [RouterLink, TranslocoPipe, UiPageHeader, UiButton, UiFormField, UiIcon, TemplateItems],
  template: `
    <ui-page-header [title]="(id() ? 'onboarding.templates.editTitle' : 'onboarding.templates.newTitle') | transloco" [crumbs]="'onboarding.templates.title' | transloco">
      <a uiButton variant="ghost" routerLink="/onboarding/templates" [queryParams]="flow() === 'offboarding' ? { process: 'offboarding' } : {}">{{ 'app.back' | transloco }}</a>
      @if (canManage) { <button uiButton variant="primary" type="button" [disabled]="saving()" (click)="save()" data-test="template-save">{{ 'app.save' | transloco }}</button> }
    </ui-page-header>
    @if (flow() === 'offboarding') { <p class="notice" data-test="template-process-note">{{ 'offboarding.templates.processNote' | transloco }}</p> }
    @if (isDefault()) { <p class="notice">{{ 'onboarding.templates.defaultNote' | transloco }}</p> }
    <section class="card meta">
      <ui-form-field #nm [label]="'onboarding.templates.name' | transloco" [required]="true" [error]="nameMissing() ? ('app.required' | transloco) : ''">
        <input [id]="nm.controlId" [value]="name()" [disabled]="!canManage" maxlength="200" (input)="name.set($any($event.target).value)" data-test="template-name" />
      </ui-form-field>
      <ui-form-field #ps [label]="'onboarding.templates.position' | transloco" [hint]="'onboarding.templates.positionHint' | transloco">
        <select [id]="ps.controlId" [disabled]="!canManage || isDefault()" (change)="positionId.set($any($event.target).value)" data-test="template-position">
          <option value="">—</option>
          @for (p of positions(); track p.id) { <option [value]="p.id" [selected]="p.id === positionId()">{{ p.name }}</option> }
        </select>
      </ui-form-field>
      <ui-form-field #dp [label]="'onboarding.templates.department' | transloco" [hint]="'onboarding.templates.departmentHint' | transloco">
        <select [id]="dp.controlId" [disabled]="!canManage || isDefault()" (change)="departmentId.set($any($event.target).value)" data-test="template-department">
          <option value="">—</option>
          @for (d of departments(); track d.id) { <option [value]="d.id" [selected]="d.id === departmentId()">{{ d.name }}</option> }
        </select>
      </ui-form-field>
    </section>

    <section class="card">
      <div class="row"><h2 class="grow">{{ 'onboarding.templates.items' | transloco }}</h2>
        @if (canManage) { <button uiButton size="sm" type="button" (click)="add()" data-test="item-add"><ui-icon name="plus" [size]="14" /> {{ 'onboarding.templates.addItem' | transloco }}</button> }</div>
      @if (options(); as ref) { <app-template-items [(items)]="items" [options]="ref" [editable]="canManage" [exit]="flow() === 'offboarding'" /> }
    </section>
  `,
  styles: `${ONBOARDING_STYLES}
    .meta { display: grid; grid-template-columns: repeat(3, 1fr); gap: 12px; margin-bottom: 16px; }
    .notice { margin: 0 0 12px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class TemplateEdit implements OnInit {
  readonly id = input<string>();
  /** Процес нового шаблона (`?process=offboarding`); для наявного береться з шаблона. */
  readonly process = input<string | undefined>(undefined);

  private readonly api = inject(OnboardingService);
  private readonly exit = inject(OffboardingService);
  private readonly org = inject(OrgService);
  private readonly router = inject(Router);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly canManage = inject(AuthService).hasPermission(PERMISSIONS.onboardingTemplateManage);

  protected readonly name = signal('');
  protected readonly positionId = signal('');
  protected readonly departmentId = signal('');
  protected readonly isDefault = signal(false);
  protected readonly items = signal<ItemRow[]>([]);
  protected readonly flow = signal('onboarding');
  protected readonly options = signal<ItemOptions | null>(null);
  protected readonly departments = signal<DepartmentDto[]>([]);
  private readonly units = signal<StaffingUnitDto[]>([]);
  protected readonly saving = signal(false);
  protected readonly nameMissing = signal(false);

  /** Посади беремо зі штатних одиниць (довідника посад окремо немає). */
  protected readonly positions = computed(() => {
    const map = new Map<string, string>();
    for (const u of this.units()) if (u.positionId) map.set(u.positionId, u.positionName);
    return [...map].map(([id, name]) => ({ id, name })).sort((a, b) => a.name.localeCompare(b.name, 'uk'));
  });

  ngOnInit(): void {
    this.org.listDepartments().subscribe((d) => this.departments.set(d));
    this.org.listStaffingUnits({}).subscribe((u) => this.units.set(u));
    const id = this.id();
    if (id) this.api.getOnboardingTemplate({ id }).subscribe((t) => { this.flow.set(t.process ?? 'onboarding'); this.loadOptions(); this.apply(t); });
    else { this.flow.set(this.process() === 'offboarding' ? 'offboarding' : 'onboarding'); this.loadOptions(); }
  }

  private loadOptions(): void {
    if (this.flow() === 'offboarding') {
      this.exit.getExitReference({}).subscribe((r) => this.options.set({
        phases: r.phases, categories: r.taskCategories, assigneeKinds: r.assigneeKinds, roles: [...EXIT_ROLES],
        phaseKey: 'offboarding.phase.', categoryKey: 'offboarding.taskCategory.', kindKey: 'offboarding.assigneeKind.', firstPhase: r.phases[0] ?? 'before_last_day',
      }));
    } else {
      this.api.getOnboardingReference({}).subscribe((r) => this.options.set(onboardingOptions(r)));
    }
  }

  private apply(t: TemplateDto): void {
    this.name.set(t.name);
    this.positionId.set(t.positionId ?? '');
    this.departmentId.set(t.departmentId ?? '');
    this.isDefault.set(t.isDefault);
    this.items.set(t.items.map(toRow));
  }

  protected add(): void { this.items.update((l) => [...l, blankItem(this.options()?.firstPhase ?? 'preboarding')]); }

  protected save(): void {
    this.nameMissing.set(!this.name().trim());
    if (this.nameMissing() || this.saving()) return;
    this.saving.set(true);
    const body = {
      process: this.flow(), name: this.name().trim(), positionId: this.positionId() || null, departmentId: this.departmentId() || null,
      items: this.items().map(toInput),
    };
    const id = this.id();
    const call = id ? this.api.updateOnboardingTemplate({ id, body }) : this.api.createOnboardingTemplate({ body });
    call.subscribe({
      next: (t) => { this.saving.set(false); this.toast.success(this.i18n.translate('onboarding.templates.saved')); void this.router.navigate(['/onboarding/templates', t.id]); },
      error: () => this.saving.set(false),
    });
  }
}
