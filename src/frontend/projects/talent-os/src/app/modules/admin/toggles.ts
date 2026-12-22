import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { AiTasksService, LegalGateDto, ToggleDto, SettingsService } from 'api';
import { UiCell, UiColumn, UiDataTable, UiPageHeader, UiSwitch, UiToastService } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { kyivDate } from '../../core/format/format.pipes';
import { PERMISSIONS } from '../../core/permissions';

@Component({
  selector: 'app-toggles',
  imports: [TranslocoPipe, UiPageHeader, UiDataTable, UiCell, UiSwitch],
  template: `
    <ui-page-header [title]="'toggles.title' | transloco" [subtitle]="'toggles.subtitle' | transloco" />
    <ui-data-table [caption]="'toggles.title' | transloco" [columns]="columns" [rows]="rows()" [loading]="loading()"
                   [emptyTitle]="'toggles.empty' | transloco" [loadingLabel]="'app.loading' | transloco">
      <ng-template uiCell="title" let-row>
        {{ $any(row).title }}
        @if (gateNote(); as note) {
          @if (isGated($any(row).key)) { <span class="gate ui-mute" data-test="gate-note">{{ note }}</span> }
        }
      </ng-template>
      <ng-template uiCell="enabled" let-row>
        <ui-switch [label]="$any(row).title" [checked]="$any(row).enabled" [disabled]="!canWrite"
                   (checkedChange)="change($any(row), $event)" />
      </ng-template>
    </ui-data-table>
  `,
  styles: `.gate { display: block; font-size: 11px; margin-top: 2px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Toggles implements OnInit {
  private readonly api = inject(SettingsService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly ai = inject(AiTasksService);
  private readonly gate = signal<LegalGateDto | null>(null);

  protected readonly canWrite = inject(AuthService).hasPermission(PERMISSIONS.togglesWrite);
  protected readonly rows = signal<ToggleDto[]>([]);
  protected readonly loading = signal(true);

  /** «Потребує висновку юриста: не затверджено / затверджено <ref> <дата>» — лише перегляд (замок у конфігурації середовища). */
  protected readonly gateNote = computed(() => {
    const g = this.gate();
    if (!g || !g.required) return null;
    return this.i18n.translate(g.open ? 'aiAdmin.gate.toggleApproved' : 'aiAdmin.gate.toggleNotApproved', { ref: g.approvalRef ?? '', date: kyivDate(g.approvedOn) });
  });
  protected isGated(key: string): boolean { return this.gate()?.types.some((t) => t.featureKey === key) ?? false; }

  protected readonly columns: UiColumn[] = (['key', 'title', 'purpose', 'ticket', 'enabled'] as const).map((k) => ({
    key: k,
    header: this.i18n.translate(`toggles.columns.${k}`),
    mono: k === 'key' || k === 'ticket',
  }));

  ngOnInit(): void {
    this.ai.getAiLegalGate().subscribe({ next: (g) => this.gate.set(g), error: () => undefined });
    this.api.listToggles().subscribe({
      next: (t) => { this.rows.set(t); this.loading.set(false); },
      error: () => this.loading.set(false),
    });
  }

  protected change(toggle: ToggleDto, enabled: boolean): void {
    this.api.setToggle({ key: toggle.key, body: { enabled } }).subscribe({
      next: (updated) => {
        this.rows.update((list) => list.map((t) => (t.key === updated.key ? updated : t)));
        this.toast.success(this.i18n.translate('toggles.changed'));
      },
      // відкат: перезавантажуємо список, щоб перемикач показав стан бекенду
      error: () => { this.rows.set([]); this.loading.set(true); this.ngOnInit(); },
    });
  }
}
