import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningRuleDto } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiEmptyState, UiStatusBadge } from 'ui';
import { listState } from '../../../core/list-state';
import { ADMIN_STYLES, AdminDepartment, AdminDirectory, PagedList, quiet } from '../admin/admin-common';
import { AdminProblem } from '../admin/admin-parts';
import { RuleForm } from './rule-form';
import { RULE_TONE, RulePanel } from './rule-panel';
import { TRIGGERS, ruleText } from './rule-text';

/** «Правила»: що HRM призначає сам після прийому, переведення чи призначення керівником. Кожне правило в списку пояснено словами. */
@Component({
  selector: 'app-rules',
  imports: [TranslocoPipe, RouterLink, UiButton, UiDataTable, UiCell, UiEmptyState, UiStatusBadge, AdminProblem, RuleForm, RulePanel],
  template: `
    <p class="note gap">{{ 'devAdmin.rule.intro' | transloco }} <a routerLink="/development" [queryParams]="{ queue: 'runs' }" data-test="rules-runs">{{ 'devAdmin.rule.runsLink' | transloco }}</a></p>
    <div class="ui-filters">
      <select [attr.aria-label]="'devAdmin.rule.when' | transloco" (change)="set({ trigger: $any($event.target).value })" data-test="rules-trigger">
        <option value="">{{ 'devAdmin.rule.anyTrigger' | transloco }}</option>
        @for (x of triggers; track x) { <option [value]="x" [selected]="x === ls.v('trigger')">{{ 'devAdmin.rule.trigger.' + x | transloco }}</option> }
      </select>
      <select [attr.aria-label]="'devAdmin.status' | transloco" (change)="set({ status: $any($event.target).value })" data-test="rules-status">
        <option value="">{{ 'devAdmin.rule.current' | transloco }}</option>
        @for (x of ['draft', 'active', 'paused', 'archived']; track x) { <option [value]="x" [selected]="x === ls.v('status')">{{ 'devAdmin.rule.st.' + x | transloco }}</option> }
      </select>
      <button uiButton variant="primary" class="push" type="button" (click)="form.set('new')" data-test="rule-create">{{ 'devAdmin.rule.create' | transloco }}</button>
    </div>
    @if (list.problem(); as p) { <app-admin-problem [kind]="p" [list]="list" /> }
    @else if (list.loaded() && list.rows().length === 0) {
      <ui-empty-state icon="workflow" [title]="(filtered() ? 'app.nothingFound' : 'devAdmin.rule.empty') | transloco" [description]="(filtered() ? 'app.nothingFoundText' : 'devAdmin.rule.emptyText') | transloco" data-test="rules-empty" />
    } @else {
      <ui-data-table [columns]="columns" [rows]="list.rows()" [caption]="'devAdmin.tab.rules' | transloco" [loading]="list.loading()" [hasMore]="!!list.cursor()" [clickable]="true"
                     rowKey="id" [activeKey]="selected()?.id ?? null" (loadMore)="list.load(true)" (rowActivate)="selected.set($event)">
        <ng-template uiCell="does" let-row><span class="does">{{ say(row) }}</span></ng-template>
        <ng-template uiCell="status" let-row><ui-status-badge [tone]="tone[row.status] ?? 'neutral'">{{ 'devAdmin.rule.st.' + row.status | transloco }}</ui-status-badge></ng-template>
      </ui-data-table>
    }
    @if (selected(); as r) {
      @if (form() === 'edit') { <app-rule-form [rule]="r" [departments]="departments()" (closed)="form.set(null)" (saved)="refresh()" /> }
      @else { <app-rule-panel [rule]="r" [departments]="departments()" (closed)="selected.set(null)" (edit)="form.set('edit')" (changed)="refresh()" /> }
    }
    @if (form() === 'new') { <app-rule-form [departments]="departments()" (closed)="form.set(null)" (saved)="refresh()" /> }
  `,
  styles: [ADMIN_STYLES, `.gap { margin-bottom: 14px; max-width: 820px; } .does { white-space: normal; }`],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Rules implements OnInit {
  private readonly api = inject(DevelopmentService);
  private readonly i18n = inject(TranslocoService);
  private readonly dir = inject(AdminDirectory);
  protected readonly ls = listState('dev-rules');
  protected readonly triggers = TRIGGERS;
  protected readonly tone = RULE_TONE;
  protected readonly filtered = computed(() => !!this.ls.v('trigger') || !!this.ls.v('status'));
  protected readonly columns: UiColumn[] = [{ key: 'title', width: '240px' }, { key: 'does' }, { key: 'status', width: '130px' }].map((c) => ({ ...c, header: this.i18n.translate(`devAdmin.rule.col.${c.key}`) }));
  protected readonly departments = signal<AdminDepartment[]>([]);
  protected readonly selected = signal<LearningRuleDto | null>(null);
  protected readonly form = signal<'new' | 'edit' | null>(null);
  protected readonly list = new PagedList<LearningRuleDto>((cursor) => this.api.listLearningRules({ trigger: this.ls.v('trigger') || undefined, status: this.ls.v('status') || undefined, cursor }, quiet()), this.ls);

  ngOnInit(): void {
    this.list.load();
    this.dir.departments().subscribe((d) => this.departments.set(d));
  }

  protected say(r: LearningRuleDto): string { return ruleText(this.i18n, r, this.departments()); }
  protected set(patch: Record<string, string>): void { void this.ls.set(patch); this.list.load(); }
  protected refresh(): void { this.form.set(null); this.selected.set(null); this.list.load(); }
}
