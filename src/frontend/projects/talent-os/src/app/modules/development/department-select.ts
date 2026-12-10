import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, model, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { DepartmentDto, OrgService } from 'api';
import { UiFormField } from 'ui';
import { quiet } from './development-common';

export interface DepartmentOption { id: string; label: string }

/** Дерево підрозділів (за `parentId`) у плоский список «з відступами» для `<select>`. */
export function departmentOptions(list: readonly DepartmentDto[]): DepartmentOption[] {
  const byParent = new Map<string | null, DepartmentDto[]>();
  const ids = new Set(list.map((d) => d.id));
  for (const d of list) {
    // Підрозділ, чий батько поза видимою областю, показуємо як корінь.
    const key = d.parentId && ids.has(d.parentId) ? d.parentId : null;
    byParent.set(key, [...(byParent.get(key) ?? []), d]);
  }
  const out: DepartmentOption[] = [];
  const walk = (parent: string | null, depth: number) => {
    for (const d of (byParent.get(parent) ?? []).sort((a, b) => a.name.localeCompare(b.name, 'uk'))) {
      out.push({ id: d.id, label: `${' '.repeat(depth)}${d.name}` });
      walk(d.id, depth + 1);
    }
  };
  walk(null, 0);
  return out;
}

/** Вибір підрозділу (`GET /org/departments`, область визначає сервер). `value` — id або порожньо («усі»). */
@Component({
  selector: 'app-department-select',
  imports: [TranslocoPipe, UiFormField],
  template: `
    <ui-form-field #f [label]="label()">
      <select [id]="f.controlId" (change)="change($event)" [attr.data-test]="testId()">
        @if (withAny()) { <option value="" [selected]="!value()">{{ 'development.filters.anyDepartment' | transloco }}</option> }
        @else { <option value="" [selected]="!value()">{{ 'development.filters.chooseDepartment' | transloco }}</option> }
        @for (o of options(); track o.id) { <option [value]="o.id" [selected]="o.id === value()">{{ o.label }}</option> }
      </select>
    </ui-form-field>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class DepartmentSelect implements OnInit {
  private readonly org = inject(OrgService);
  readonly label = input.required<string>();
  readonly testId = input('department');
  readonly withAny = input(true);
  /** `true` — після вибору поле повертається до «Оберіть…» (вибір додає елемент до списку в батьківському компоненті). */
  readonly resetAfterPick = input(false);
  readonly value = model('');
  private readonly list = signal<DepartmentDto[]>([]);
  protected readonly options = computed(() => departmentOptions(this.list()));

  protected change(e: Event): void {
    const el = e.target as HTMLSelectElement;
    this.value.set(el.value);
    if (this.resetAfterPick()) { el.value = ''; this.value.set(''); }
  }

  ngOnInit(): void {
    this.org.listDepartments({}, quiet()).subscribe({ next: (l) => this.list.set(l), error: () => this.list.set([]) });
  }
}
