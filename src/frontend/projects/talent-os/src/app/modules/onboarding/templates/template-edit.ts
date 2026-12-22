import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DepartmentDto, OffboardingService, OnboardingService, OrgService, StaffingUnitDto, TemplateDto } from 'api';
import { UiButton, UiFormField, UiIcon, UiPageHeader, UiToastService } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { PERMISSIONS } from '../../../core/permissions';
import { ONBOARDING_STYLES, trimOrNull } from '../common';
import { EXIT_ROLES } from '../offboarding/offboarding-common';

interface ItemRow {
  phase: string; category: string; title: string; description: string; assigneeKind: string; assigneeRole: string;
  offsetDays: number | null; requiresApproval: boolean; documentRequired: boolean; processStep: number | null;
}

/** Довідкові значення пунктів: для адаптації й для звільнення різні фази, категорії й виконавці; `*Key` — префікс ключів перекладу. */
interface Options {
  phases: string[]; categories: string[]; assigneeKinds: string[]; roles: string[]; phaseKey: string; categoryKey: string; kindKey: string; firstPhase: string;
}

const blankItem = (phase: string): ItemRow => ({
  phase, category: 'other', title: '', description: '', assigneeKind: 'role', assigneeRole: 'hr_admin', offsetDays: null, requiresApproval: false, documentRequired: false, processStep: null,
});

/** Редактор шаблону: назва, посада й/або підрозділ, пункти (фаза, категорія, виконавець, строк від виходу, погодження). */
@Component({
  selector: 'app-template-edit',
  imports: [RouterLink, TranslocoPipe, UiPageHeader, UiButton, UiFormField, UiIcon],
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
      @if (options(); as ref) {
        <div class="items" data-test="items">
          @for (it of items(); track $index; let i = $index) {
            <div class="item" [attr.data-test]="'item-' + i">
              <ui-form-field #t1 [label]="'onboarding.taskForm.title' | transloco" class="c-title">
                <input [id]="t1.controlId" [value]="it.title" [disabled]="!canManage" maxlength="300" (input)="patch(i, { title: $any($event.target).value })" data-test="item-title" />
              </ui-form-field>
              <ui-form-field #t2 [label]="'onboarding.taskForm.phase' | transloco">
                <select [id]="t2.controlId" [disabled]="!canManage" (change)="patch(i, { phase: $any($event.target).value })">
                  @for (p of ref.phases; track p) { <option [value]="p" [selected]="p === it.phase">{{ ref.phaseKey + p | transloco }}</option> }
                </select>
              </ui-form-field>
              <ui-form-field #t3 [label]="'onboarding.taskForm.category' | transloco">
                <select [id]="t3.controlId" [disabled]="!canManage" (change)="patch(i, { category: $any($event.target).value })">
                  @for (c of ref.categories; track c) { <option [value]="c" [selected]="c === it.category">{{ ref.categoryKey + c | transloco }}</option> }
                </select>
              </ui-form-field>
              <ui-form-field #t4 [label]="'onboarding.taskForm.assigneeKind' | transloco">
                <select [id]="t4.controlId" [disabled]="!canManage" (change)="patch(i, { assigneeKind: $any($event.target).value })">
                  @for (k of ref.assigneeKinds; track k) { <option [value]="k" [selected]="k === it.assigneeKind">{{ ref.kindKey + k | transloco }}</option> }
                </select>
              </ui-form-field>
              @if (it.assigneeKind === 'role') {
                <ui-form-field #t5 [label]="'onboarding.taskForm.assigneeRole' | transloco">
                  <select [id]="t5.controlId" [disabled]="!canManage" (change)="patch(i, { assigneeRole: $any($event.target).value })">
                    @for (r of ref.roles; track r) { <option [value]="r" [selected]="r === it.assigneeRole">{{ 'onboarding.role.' + r | transloco }}</option> }
                  </select>
                </ui-form-field>
              }
              <ui-form-field #t6 [label]="(flow() === 'offboarding' ? 'offboarding.templates.offset' : 'onboarding.templates.offset') | transloco" [hint]="(flow() === 'offboarding' ? 'offboarding.templates.offsetHint' : 'onboarding.templates.offsetHint') | transloco">
                <input [id]="t6.controlId" type="number" min="-60" max="365" [value]="it.offsetDays ?? ''" [disabled]="!canManage" (input)="patch(i, { offsetDays: $any($event.target).value === '' ? null : +$any($event.target).value })" />
              </ui-form-field>
              <label class="check"><input type="checkbox" [checked]="it.requiresApproval" [disabled]="!canManage" (change)="patch(i, { requiresApproval: $any($event.target).checked })" /> {{ 'onboarding.task.requiresApproval' | transloco }}</label>
              @if (it.category === 'hr_document') {
                <label class="check doc"><input type="checkbox" [checked]="it.documentRequired" [disabled]="!canManage" (change)="patch(i, { documentRequired: $any($event.target).checked })" data-test="item-document" /> {{ 'onboarding.document.required' | transloco }}</label>
              }
              @if (canManage) {
                <div class="row ctl">
                  <button uiButton size="sm" variant="ghost" type="button" [disabled]="i === 0" (click)="move(i, -1)" [attr.aria-label]="'onboarding.templates.up' | transloco">↑</button>
                  <button uiButton size="sm" variant="ghost" type="button" [disabled]="i === items().length - 1" (click)="move(i, 1)" [attr.aria-label]="'onboarding.templates.down' | transloco">↓</button>
                  <button uiButton size="sm" variant="ghost" type="button" (click)="remove(i)" data-test="item-remove"><ui-icon name="trash" [size]="14" /></button>
                </div>
              }
            </div>
          } @empty { <p class="ui-mute">{{ 'onboarding.templates.noItems' | transloco }}</p> }
        </div>
      }
    </section>
  `,
  styles: `${ONBOARDING_STYLES}
    .meta { display: grid; grid-template-columns: repeat(3, 1fr); gap: 12px; margin-bottom: 16px; }
    .item { display: grid; grid-template-columns: 2fr 1fr 1fr 1fr 1fr 110px; gap: 10px; align-items: end; padding: 10px 0; border-top: 1px solid var(--ui-line); }
    .item:first-child { border-top: 0; }
    .item .check { order: 1; }
    .item .doc { grid-column: 2 / 4; }
    .item .ctl { order: 2; grid-column: 4 / -1; justify-self: end; flex-wrap: nowrap; }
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
  protected readonly options = signal<Options | null>(null);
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
      this.api.getOnboardingReference({}).subscribe((r) => this.options.set({
        phases: r.phases, categories: r.categories, assigneeKinds: r.assigneeKinds, roles: r.assigneeRoles,
        phaseKey: 'onboarding.phase.', categoryKey: 'onboarding.category.', kindKey: 'onboarding.assigneeKind.', firstPhase: 'preboarding',
      }));
    }
  }

  private apply(t: TemplateDto): void {
    this.name.set(t.name);
    this.positionId.set(t.positionId ?? '');
    this.departmentId.set(t.departmentId ?? '');
    this.isDefault.set(t.isDefault);
    this.items.set(t.items.map((i) => ({
      phase: i.phase, category: i.category, title: i.title, description: i.description ?? '', assigneeKind: i.assigneeKind,
      assigneeRole: i.assigneeRole ?? 'hr_admin', offsetDays: i.offsetDays == null ? null : Number(i.offsetDays), requiresApproval: i.requiresApproval, documentRequired: i.documentRequired,
      processStep: i.processStep == null ? null : Number(i.processStep),
    })));
  }

  protected add(): void { this.items.update((l) => [...l, blankItem(this.options()?.firstPhase ?? 'preboarding')]); }
  protected remove(i: number): void { this.items.update((l) => l.filter((_, idx) => idx !== i)); }
  protected patch(i: number, p: Partial<ItemRow>): void { this.items.update((l) => l.map((it, idx) => (idx === i ? { ...it, ...p } : it))); }
  protected move(i: number, d: number): void {
    this.items.update((l) => { const n = [...l]; [n[i], n[i + d]] = [n[i + d], n[i]]; return n; });
  }

  protected save(): void {
    this.nameMissing.set(!this.name().trim());
    if (this.nameMissing() || this.saving()) return;
    this.saving.set(true);
    const body = {
      process: this.flow(), name: this.name().trim(), positionId: this.positionId() || null, departmentId: this.departmentId() || null,
      items: this.items().map((i) => ({
        phase: i.phase, category: i.category, title: i.title.trim(), description: trimOrNull(i.description), assigneeKind: i.assigneeKind,
        assigneeRole: i.assigneeKind === 'role' ? i.assigneeRole : null, offsetDays: i.offsetDays, requiresApproval: i.requiresApproval,
        documentRequired: i.category === 'hr_document' && i.documentRequired, processStep: i.processStep,
      })),
    };
    const id = this.id();
    const call = id ? this.api.updateOnboardingTemplate({ id, body }) : this.api.createOnboardingTemplate({ body });
    call.subscribe({
      next: (t) => { this.saving.set(false); this.toast.success(this.i18n.translate('onboarding.templates.saved')); void this.router.navigate(['/onboarding/templates', t.id]); },
      error: () => this.saving.set(false),
    });
  }
}
