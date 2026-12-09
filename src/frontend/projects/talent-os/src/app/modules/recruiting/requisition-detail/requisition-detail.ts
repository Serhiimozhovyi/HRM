import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { FormControl, ReactiveFormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { RecruitingService, RequisitionDto } from 'api';
import { Observable } from 'rxjs';
import { UiButton, UiFormField, UiPageHeader, UiToastService } from 'ui';
import { HasPermissionDirective } from '../../../core/auth/has-permission.directive';
import { KyivDatePipe, UahPipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { RequisitionStatusBadge } from '../requisition-status-badge';

@Component({
  selector: 'app-requisition-detail',
  imports: [
    ReactiveFormsModule, RouterLink, TranslocoPipe, UiPageHeader, UiButton, UiFormField, HasPermissionDirective,
    RequisitionStatusBadge, KyivDatePipe, UahPipe,
  ],
  templateUrl: './requisition-detail.html',
  styleUrl: './requisition-detail.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequisitionDetail implements OnInit {
  /** Параметр маршруту `:id` (withComponentInputBinding). */
  readonly id = input.required<string>();

  private readonly api = inject(RecruitingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly perms = PERMISSIONS;
  protected readonly requisition = signal<RequisitionDto | null>(null);
  protected readonly busy = signal(false);
  protected readonly rejecting = signal(false);
  protected readonly reason = new FormControl('', { nonNullable: true });

  ngOnInit(): void {
    this.api.getRequisition({ id: this.id() }).subscribe((r) => this.requisition.set(r));
  }

  protected submit(): void {
    this.run(this.api.submitRequisition({ id: this.id() }), 'requisitions.detail.submitted');
  }

  protected approve(): void {
    this.run(this.api.approveRequisition({ id: this.id() }), 'requisitions.detail.approved');
  }

  protected reject(): void {
    this.run(
      this.api.rejectRequisition({ id: this.id(), body: { comment: this.reason.value || null } }),
      'requisitions.detail.rejected',
      () => this.rejecting.set(false),
    );
  }

  private run(call: Observable<RequisitionDto>, messageKey: string, done?: () => void): void {
    if (this.busy()) return;
    this.busy.set(true);
    call.subscribe({
      next: (r) => {
        this.requisition.set(r);
        this.toast.success(this.i18n.translate(messageKey));
        this.busy.set(false);
        done?.();
      },
      error: () => this.busy.set(false),
    });
  }
}
