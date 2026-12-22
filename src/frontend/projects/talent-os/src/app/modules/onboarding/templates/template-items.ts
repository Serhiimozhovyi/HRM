import { ChangeDetectionStrategy, Component, input, model } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { ReferenceDto, TemplateItemDto, TemplateItemInput } from 'api';
import { UiButton, UiFormField, UiIcon } from 'ui';
import { ONBOARDING_STYLES, trimOrNull } from '../common';

export interface ItemRow {
  phase: string; category: string; title: string; description: string; assigneeKind: string; assigneeRole: string;
  offsetDays: number | null; requiresApproval: boolean; documentRequired: boolean; processStep: number | null;
}

/** Довідкові значення пунктів: для адаптації й для звільнення різні фази, категорії й виконавці; `*Key` — префікс ключів перекладу. */
export interface ItemOptions {
  phases: string[]; categories: string[]; assigneeKinds: string[]; roles: string[]; phaseKey: string; categoryKey: string; kindKey: string; firstPhase: string;
}

export const blankItem = (phase: string): ItemRow => ({
  phase, category: 'other', title: '', description: '', assigneeKind: 'role', assigneeRole: 'hr_admin', offsetDays: null, requiresApproval: false, documentRequired: false, processStep: null,
});

export const onboardingOptions = (r: ReferenceDto): ItemOptions => ({
  phases: r.phases, categories: r.categories, assigneeKinds: r.assigneeKinds, roles: r.assigneeRoles,
  phaseKey: 'onboarding.phase.', categoryKey: 'onboarding.category.', kindKey: 'onboarding.assigneeKind.', firstPhase: 'preboarding',
});

export const toRow = (i: TemplateItemDto): ItemRow => ({
  phase: i.phase, category: i.category, title: i.title, description: i.description ?? '', assigneeKind: i.assigneeKind,
  assigneeRole: i.assigneeRole ?? 'hr_admin', offsetDays: i.offsetDays == null ? null : Number(i.offsetDays), requiresApproval: i.requiresApproval, documentRequired: i.documentRequired,
  processStep: i.processStep == null ? null : Number(i.processStep),
});

export const toInput = (i: ItemRow): TemplateItemInput => ({
  phase: i.phase, category: i.category, title: i.title.trim(), description: trimOrNull(i.description), assigneeKind: i.assigneeKind,
  assigneeRole: i.assigneeKind === 'role' ? i.assigneeRole : null, offsetDays: i.offsetDays, requiresApproval: i.requiresApproval,
  documentRequired: i.category === 'hr_document' && i.documentRequired, processStep: i.processStep,
});

/** Пункти плану: спільний редактор для шаблону (кадровик) і пропозиції змін (керівник). */
@Component({
  selector: 'app-template-items',
  imports: [TranslocoPipe, UiButton, UiFormField, UiIcon],
  template: `
    <div class="items" data-test="items">
      @for (it of items(); track $index; let i = $index) {
        <div class="item" [attr.data-test]="'item-' + i">
          <ui-form-field #t1 [label]="'onboarding.taskForm.title' | transloco" class="c-title">
            <input [id]="t1.controlId" [value]="it.title" [disabled]="!editable()" maxlength="300" (input)="patch(i, { title: $any($event.target).value })" data-test="item-title" />
          </ui-form-field>
          <ui-form-field #t2 [label]="'onboarding.taskForm.phase' | transloco">
            <select [id]="t2.controlId" [disabled]="!editable()" (change)="patch(i, { phase: $any($event.target).value })">
              @for (p of options().phases; track p) { <option [value]="p" [selected]="p === it.phase">{{ options().phaseKey + p | transloco }}</option> }
            </select>
          </ui-form-field>
          <ui-form-field #t3 [label]="'onboarding.taskForm.category' | transloco">
            <select [id]="t3.controlId" [disabled]="!editable()" (change)="patch(i, { category: $any($event.target).value })">
              @for (c of options().categories; track c) { <option [value]="c" [selected]="c === it.category">{{ options().categoryKey + c | transloco }}</option> }
            </select>
          </ui-form-field>
          <ui-form-field #t4 [label]="'onboarding.taskForm.assigneeKind' | transloco">
            <select [id]="t4.controlId" [disabled]="!editable()" (change)="patch(i, { assigneeKind: $any($event.target).value })">
              @for (k of options().assigneeKinds; track k) { <option [value]="k" [selected]="k === it.assigneeKind">{{ options().kindKey + k | transloco }}</option> }
            </select>
          </ui-form-field>
          @if (it.assigneeKind === 'role') {
            <ui-form-field #t5 [label]="'onboarding.taskForm.assigneeRole' | transloco">
              <select [id]="t5.controlId" [disabled]="!editable()" (change)="patch(i, { assigneeRole: $any($event.target).value })">
                @for (r of options().roles; track r) { <option [value]="r" [selected]="r === it.assigneeRole">{{ 'onboarding.role.' + r | transloco }}</option> }
              </select>
            </ui-form-field>
          }
          <ui-form-field #t6 [label]="(exit() ? 'offboarding.templates.offset' : 'onboarding.templates.offset') | transloco" [hint]="(exit() ? 'offboarding.templates.offsetHint' : 'onboarding.templates.offsetHint') | transloco">
            <input [id]="t6.controlId" type="number" min="-60" max="365" [value]="it.offsetDays ?? ''" [disabled]="!editable()" (input)="patch(i, { offsetDays: $any($event.target).value === '' ? null : +$any($event.target).value })" />
          </ui-form-field>
          <label class="check"><input type="checkbox" [checked]="it.requiresApproval" [disabled]="!editable()" (change)="patch(i, { requiresApproval: $any($event.target).checked })" /> {{ 'onboarding.task.requiresApproval' | transloco }}</label>
          @if (it.category === 'hr_document') {
            <label class="check doc"><input type="checkbox" [checked]="it.documentRequired" [disabled]="!editable()" (change)="patch(i, { documentRequired: $any($event.target).checked })" data-test="item-document" /> {{ 'onboarding.document.required' | transloco }}</label>
          }
          @if (editable()) {
            <div class="row ctl">
              <button uiButton size="sm" variant="ghost" type="button" [disabled]="i === 0" (click)="move(i, -1)" [attr.aria-label]="'onboarding.templates.up' | transloco">↑</button>
              <button uiButton size="sm" variant="ghost" type="button" [disabled]="i === items().length - 1" (click)="move(i, 1)" [attr.aria-label]="'onboarding.templates.down' | transloco">↓</button>
              <button uiButton size="sm" variant="ghost" type="button" (click)="remove(i)" data-test="item-remove"><ui-icon name="trash" [size]="14" /></button>
            </div>
          }
        </div>
      } @empty { <p class="ui-mute">{{ 'onboarding.templates.noItems' | transloco }}</p> }
    </div>
  `,
  styles: `${ONBOARDING_STYLES}
    .item { display: grid; grid-template-columns: 2fr 1fr 1fr 1fr 1fr 110px; gap: 10px; align-items: end; padding: 10px 0; border-top: 1px solid var(--ui-line); }
    .item:first-child { border-top: 0; }
    .item .check { order: 1; }
    .item .doc { grid-column: 2 / 4; }
    .item .ctl { order: 2; grid-column: 4 / -1; justify-self: end; flex-wrap: nowrap; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class TemplateItems {
  readonly items = model.required<ItemRow[]>();
  readonly options = input.required<ItemOptions>();
  readonly editable = input(true);
  /** Пункти звільнення: строк рахують від останнього дня, а не від виходу. */
  readonly exit = input(false);

  protected remove(i: number): void { this.items.update((l) => l.filter((_, idx) => idx !== i)); }
  protected patch(i: number, p: Partial<ItemRow>): void { this.items.update((l) => l.map((it, idx) => (idx === i ? { ...it, ...p } : it))); }
  protected move(i: number, d: number): void {
    this.items.update((l) => { const n = [...l]; [n[i], n[i + d]] = [n[i + d], n[i]]; return n; });
  }
}
