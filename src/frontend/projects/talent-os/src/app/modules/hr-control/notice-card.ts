import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { HrControlNoticeDto, HrControlService } from 'api';
import { UiButton, UiEmptyState, UiPageHeader } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { CONTROL_STYLES, num, quiet } from './control-common';

/**
 * «Строк працівника» (`/hr-control/notices/:id`): картка повідомлення для керівника-адресата. Лише ПІБ, посада, підрозділ, вид строку й дата;
 * для військового строку немає жодних облікових подробиць, лише підказка звернутися до військово-облікового столу.
 */
@Component({
  selector: 'app-notice-card',
  imports: [RouterLink, TranslocoPipe, UiButton, UiEmptyState, UiPageHeader, KyivDatePipe],
  template: `
    <ui-page-header [title]="'hrControl.notice.title' | transloco" />
    @if (notFound()) {
      <ui-empty-state icon="info" [title]="'hrControl.notice.notFound' | transloco" [description]="'hrControl.notice.notFoundText' | transloco" data-test="notice-not-found">
        <a uiButton routerLink="/">{{ 'nav.items.home' | transloco }}</a>
      </ui-empty-state>
    } @else if (notice(); as n) {
      <section class="card" style="max-width: 640px" data-test="notice">
        <dl>
          <dt>{{ 'hrControl.notice.person' | transloco }}</dt><dd data-test="notice-person"><strong>{{ n.personName }}</strong></dd>
          <dt>{{ 'hrControl.notice.position' | transloco }}</dt><dd data-test="notice-position">{{ n.positionName ?? '—' }}</dd>
          <dt>{{ 'hrControl.notice.department' | transloco }}</dt><dd>{{ n.departmentName ?? '—' }}</dd>
          <dt>{{ 'hrControl.notice.kind' | transloco }}</dt><dd data-test="notice-kind">{{ n.kindName }}</dd>
          <dt>{{ 'hrControl.notice.date' | transloco }}</dt><dd class="ui-mono" data-test="notice-date">{{ n.dueOn | kyivDate }}</dd>
          <dt>{{ 'hrControl.notice.left' | transloco }}</dt><dd>{{ (num(n.daysLeft) < 0 ? 'hrControl.daysOverdue' : 'hrControl.days') | transloco: { n: abs(num(n.daysLeft)) } }}</dd>
          @if (n.hint) { <dt>{{ 'hrControl.notice.hint' | transloco }}</dt><dd data-test="notice-hint">{{ n.hint }}</dd> }
        </dl>
      </section>
    }
  `,
  styles: CONTROL_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class NoticeCard implements OnInit {
  readonly id = input.required<string>();
  private readonly api = inject(HrControlService);
  protected readonly notice = signal<HrControlNoticeDto | null>(null);
  protected readonly notFound = signal(false);
  protected readonly num = num;
  protected readonly abs = Math.abs;

  ngOnInit(): void {
    this.api.getHrControlNotice({ deadlineId: this.id() }, quiet()).subscribe({
      next: (n) => this.notice.set(n),
      error: (e) => { if (e instanceof HttpErrorResponse && (e.status === 404 || e.status === 403)) this.notFound.set(true); },
    });
  }
}
