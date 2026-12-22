import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DepartmentDto, OnboardingService, OrgService, StaffingUnitDto, TemplateDto } from 'api';
import { UiButton, UiFormField, UiIcon, UiPageHeader, UiToastService } from 'ui';
import { ONBOARDING_STYLES } from '../common';
import { ItemOptions, ItemRow, TemplateItems, blankItem, onboardingOptions, toInput, toRow } from './template-items';

/** Керівник пропонує зміни до плану адаптації свого підрозділу: починає з плану, що діє зараз, і пояснює, що й навіщо змінює. */
@Component({
  selector: 'app-proposal-create',
  imports: [RouterLink, TranslocoPipe, UiPageHeader, UiButton, UiFormField, UiIcon, TemplateItems],
  template: `
    <ui-page-header [title]="'onboarding.proposals.newTitle' | transloco" [crumbs]="'onboarding.proposals.title' | transloco">
      <a uiButton variant="ghost" routerLink="/onboarding/template-proposals">{{ 'app.back' | transloco }}</a>
      <button uiButton variant="primary" type="button" [disabled]="saving() || !base()" (click)="save()" data-test="proposal-save">{{ 'onboarding.proposals.send' | transloco }}</button>
    </ui-page-header>
    <p class="notice">{{ 'onboarding.proposals.note' | transloco }}</p>
    <section class="card meta">
      <ui-form-field #dp [label]="'onboarding.templates.department' | transloco" [hint]="'onboarding.templates.departmentHint' | transloco" [required]="true">
        <select [id]="dp.controlId" (change)="setDepartment($any($event.target).value)" data-test="proposal-department">
          <option value="">—</option>
          @for (d of departments(); track d.id) { <option [value]="d.id" [selected]="d.id === departmentId()">{{ d.name }}</option> }
        </select>
      </ui-form-field>
      <ui-form-field #ps [label]="'onboarding.templates.position' | transloco" [hint]="'onboarding.templates.positionHint' | transloco">
        <select [id]="ps.controlId" [disabled]="!departmentId()" (change)="setPosition($any($event.target).value)" data-test="proposal-position">
          <option value="">—</option>
          @for (p of positions(); track p.id) { <option [value]="p.id" [selected]="p.id === positionId()">{{ p.name }}</option> }
        </select>
      </ui-form-field>
    </section>
    @if (base(); as b) {
      <section class="card">
        <ui-form-field #cm [label]="'onboarding.proposals.comment' | transloco" [hint]="'onboarding.proposals.commentHint' | transloco" [required]="true" [error]="commentMissing() ? ('app.required' | transloco) : ''">
          <textarea [id]="cm.controlId" rows="3" maxlength="1000" [value]="comment()" (input)="comment.set($any($event.target).value)" data-test="proposal-comment"></textarea>
        </ui-form-field>
      </section>
      <section class="card">
        <div class="row"><h2 class="grow">{{ 'onboarding.templates.items' | transloco }}</h2>
          <button uiButton size="sm" type="button" (click)="add()" data-test="item-add"><ui-icon name="plus" [size]="14" /> {{ 'onboarding.templates.addItem' | transloco }}</button></div>
        <p class="ui-mute">{{ 'onboarding.proposals.basedOn' | transloco: { name: b.name } }}</p>
        @if (options(); as ref) { <app-template-items [(items)]="items" [options]="ref" /> }
        @if (itemsInvalid()) { <p class="notice warn" data-test="items-invalid">{{ 'onboarding.proposals.itemsInvalid' | transloco }}</p> }
      </section>
    } @else {
      <p class="ui-mute" data-test="proposal-pick">{{ 'onboarding.proposals.pickDepartment' | transloco }}</p>
    }
  `,
  styles: `${ONBOARDING_STYLES}
    .card { margin-bottom: 16px; }
    .meta { display: grid; grid-template-columns: repeat(2, 1fr); gap: 12px; }
    .notice { margin: 0 0 12px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ProposalCreate implements OnInit {
  private readonly api = inject(OnboardingService);
  private readonly org = inject(OrgService);
  private readonly router = inject(Router);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly departments = signal<DepartmentDto[]>([]);
  private readonly units = signal<StaffingUnitDto[]>([]);
  protected readonly options = signal<ItemOptions | null>(null);
  protected readonly departmentId = signal('');
  protected readonly positionId = signal('');
  protected readonly base = signal<TemplateDto | null>(null);
  protected readonly items = signal<ItemRow[]>([]);
  protected readonly comment = signal('');
  protected readonly saving = signal(false);
  protected readonly commentMissing = signal(false);
  protected readonly itemsInvalid = signal(false);
  private request = 0;

  protected readonly positions = computed(() => {
    const map = new Map<string, string>();
    for (const u of this.units()) if (u.positionId) map.set(u.positionId, u.positionName);
    return [...map].map(([id, name]) => ({ id, name })).sort((a, b) => a.name.localeCompare(b.name, 'uk'));
  });

  ngOnInit(): void {
    this.org.listDepartments().subscribe((d) => this.departments.set(d));
    this.api.getOnboardingReference({}).subscribe((r) => this.options.set(onboardingOptions(r)));
  }

  protected setDepartment(id: string): void {
    this.departmentId.set(id);
    this.positionId.set('');
    this.units.set([]);
    if (id) this.org.listStaffingUnits({ departmentId: id }).subscribe((u) => { if (this.departmentId() === id) this.units.set(u); });
    this.loadBase();
  }

  protected setPosition(id: string): void { this.positionId.set(id); this.loadBase(); }

  /** Інша посада чи підрозділ — інший чинний план, тож пункти беремо з нього заново. Відповідь на попередній вибір відкидаємо. */
  private loadBase(): void {
    const n = ++this.request;
    this.base.set(null);
    if (!this.departmentId()) return;
    this.api.getTemplateProposalBase({ departmentId: this.departmentId(), positionId: this.positionId() || undefined }).subscribe((t) => {
      if (n !== this.request) return;
      this.items.set(t.items.map(toRow));
      this.base.set(t);
    });
  }

  protected add(): void { this.items.update((l) => [...l, blankItem(this.options()?.firstPhase ?? 'preboarding')]); }

  protected save(): void {
    this.commentMissing.set(!this.comment().trim());
    this.itemsInvalid.set(!this.items().length || this.items().some((i) => !i.title.trim()));
    if (this.commentMissing() || this.itemsInvalid() || this.saving()) return;
    this.saving.set(true);
    const body = { departmentId: this.departmentId(), positionId: this.positionId() || null, comment: this.comment().trim(), items: this.items().map(toInput) };
    this.api.createTemplateProposal({ body }).subscribe({
      next: (c) => { this.toast.success(this.i18n.translate('onboarding.proposals.sent')); void this.router.navigate(['/onboarding/template-proposals', c.proposal.id]); },
      error: () => this.saving.set(false),
    });
  }
}
