import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { AccessMatrixDto, OnboardingService } from 'api';
import { UiButton, UiEmptyState, UiIcon, UiPageHeader } from 'ui';
import { ONBOARDING_STYLES } from '../common';

/** «Матриця доступів» (екран 02): рядки — пункти категорій обліковий запис / доступ / техніка / робоче місце, стовпці — посади з шаблонами. */
@Component({
  selector: 'app-access-matrix',
  imports: [RouterLink, TranslocoPipe, UiPageHeader, UiButton, UiEmptyState, UiIcon],
  template: `
    <ui-page-header [title]="'onboarding.matrix.title' | transloco" [subtitle]="'onboarding.matrix.subtitle' | transloco">
      <a uiButton routerLink="/onboarding/templates">{{ 'onboarding.nav.templates' | transloco }}</a>
    </ui-page-header>
    @if (matrix(); as m) {
      @if (m.rows.length === 0) {
        <ui-empty-state icon="shield" [title]="'onboarding.matrix.empty' | transloco" />
      } @else {
        <div class="scroll card">
          <table data-test="matrix">
            <thead>
              <tr>
                <th>{{ 'onboarding.matrix.item' | transloco }}</th>
                @for (c of m.columns; track c.templateId) {
                  <th><a [routerLink]="['/onboarding/templates', c.templateId]">{{ c.positionName || c.templateName }}</a>
                    @if (c.isDefault) { <span class="chip">{{ 'onboarding.templates.default' | transloco }}</span> }</th>
                }
              </tr>
            </thead>
            <tbody>
              @for (r of m.rows; track r.title + r.category) {
                <tr>
                  <td><strong>{{ r.title }}</strong><div class="ui-mute">{{ 'onboarding.category.' + r.category | transloco }}</div></td>
                  @for (cell of r.cells; track cell.templateId) {
                    <td class="cell" [attr.data-present]="cell.present">
                      @if (cell.present) {
                        <ui-icon name="check" [size]="14" />
                        @if (cell.assigneeRole) { <span class="ui-mute small">{{ 'onboarding.role.' + cell.assigneeRole | transloco }}</span> }
                        @if (cell.requiresApproval) { <span class="chip">{{ 'onboarding.matrix.approval' | transloco }}</span> }
                      } @else { <span class="ui-mute">—</span> }
                    </td>
                  }
                </tr>
              }
            </tbody>
          </table>
        </div>
      }
    }
  `,
  styles: `${ONBOARDING_STYLES}
    .scroll { overflow: auto; padding: 0; }
    table { border-collapse: collapse; width: 100%; font-size: 13px; }
    th, td { padding: 9px 12px; border-bottom: 1px solid var(--ui-line); text-align: left; vertical-align: top; }
    th { background: var(--ui-bg-2); font-weight: 600; white-space: nowrap; }
    .cell { white-space: nowrap; }
    .small { font-size: 12px; margin: 0 4px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AccessMatrix implements OnInit {
  private readonly api = inject(OnboardingService);
  protected readonly matrix = signal<AccessMatrixDto | null>(null);
  ngOnInit(): void { this.api.getOnboardingAccessMatrix({}).subscribe((m) => this.matrix.set(m)); }
}
