import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { HttpContext } from '@angular/common/http';
import { SILENT_ERRORS } from '../../core/http/error.interceptor';
import { Router } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { PsychologyService, ScheduleItemDto, TeamMemberDto } from 'api';
import { UiButton, UiDialog, UiFormField, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { BOOKING_TONE, PSYCH_STYLES, addDays, isUnavailable, kyivDayShort, kyivHm, kyivInstant, kyivToday, kyivYmd, trimOrNull, weekStart } from './psych-common';
import { PsychUnavailable } from './psych-unavailable';
import { MoveBooking } from './move-booking';
import { SlotDialog } from './slot-dialog';

type Pending = { kind: 'cancel' | 'delete'; item: ScheduleItemDto } | null;

/** Розклад на тиждень: слоти й записи з іменами клієнтів (кожне відкриття — запис у журналі доступу), дії над записом, шаблон слотів. */
@Component({
  selector: 'app-psych-schedule',
  imports: [TranslocoPipe, UiPageHeader, UiButton, UiFormField, UiStatusBadge, UiDialog, SlotDialog, MoveBooking, PsychUnavailable],
  template: `
    <ui-page-header [title]="'psych.schedule.title' | transloco" [subtitle]="'psych.schedule.subtitle' | transloco">
      <button uiButton type="button" (click)="dialog.set('slot')" data-test="add-slot">{{ 'psych.schedule.addSlot' | transloco }}</button>
      <button uiButton variant="primary" type="button" (click)="dialog.set('pattern')" data-test="add-pattern">{{ 'psych.schedule.addPattern' | transloco }}</button>
    </ui-page-header>

    @if (unavailable()) {
      <app-psych-unavailable />
    } @else {
      <div class="filters">
        <button uiButton size="sm" type="button" (click)="shift(-7)" data-test="week-prev">‹</button>
        <button uiButton size="sm" type="button" (click)="today()" data-test="week-today">{{ 'psych.schedule.today' | transloco }}</button>
        <button uiButton size="sm" type="button" (click)="shift(7)" data-test="week-next">›</button>
        <strong data-test="week-label">{{ weekLabel() }}</strong>
        @if (team().length > 1) {
          <ui-form-field #sf [label]="'psych.schedule.staff' | transloco">
            <select [id]="sf.controlId" (change)="pickStaff($any($event.target).value)" data-test="staff-select">
              @for (m of team(); track m.id) { <option [value]="m.id" [selected]="m.id === staffId()">{{ m.name }}</option> }
            </select>
          </ui-form-field>
        }
      </div>

      <div class="week" data-test="week">
        @for (d of dayList(); track d.ymd) {
          <section class="col" [class.today]="d.ymd === todayYmd">
            <h3>{{ d.label }}</h3>
            @for (it of d.items; track it.slotId) {
              <button type="button" class="item" [class.booked]="it.booking" [class.blocked]="it.slotStatus === 'blocked'" [class.sel]="sel()?.slotId === it.slotId"
                      (click)="select(it)" data-test="slot">
                <span class="t">{{ hm(it.startsAt) }}–{{ hm(it.endsAt) }}</span>
                @if (it.booking; as b) {
                  <span class="who">{{ 'psych.schedule.booked' | transloco }}</span>
                  <ui-status-badge [tone]="tone(b.status)">{{ 'psych.bookingStatus.' + b.status | transloco }}</ui-status-badge>
                } @else if (it.slotStatus === 'blocked') {
                  <span class="ui-mute small">{{ 'psych.schedule.blocked' | transloco }}</span>
                } @else {
                  <span class="ui-mute small">{{ 'psych.schedule.free' | transloco }}</span>
                }
              </button>
            } @empty { <span class="ui-mute small">—</span> }
          </section>
        }
      </div>

      @if (sel(); as it) {
        <section class="card panel" data-test="slot-panel">
          <h2>{{ hm(it.startsAt) }}–{{ hm(it.endsAt) }} · {{ day(it.startsAt) }}
            <button uiButton size="sm" variant="ghost" type="button" class="close" (click)="select(null)" data-test="panel-close">{{ 'app.close' | transloco }}</button></h2>
          <div class="row">
            @for (f of it.formats; track f) { <span class="chip">{{ 'psych.format.' + f | transloco }}</span> }
          </div>
          @if (it.booking; as b) {
            <dl>
              <dt>{{ 'psych.schedule.client' | transloco }}</dt>
              <dd data-test="client-name">
                @if (revealed(); as r) { {{ r }} }
                @else {
                  <span class="ui-mute">{{ 'psych.card.nameHidden' | transloco: { code: b.clientCode ?? '—' } }}</span>
                  <button uiButton size="sm" variant="ghost" type="button" [disabled]="revealing()" (click)="revealName(b.clientId)" data-test="reveal-name">
                    {{ 'psych.schedule.showName' | transloco }}</button>
                  @if (revealFailed()) { <span class="ui-mute small" data-test="reveal-failed">{{ 'psych.schedule.nameUnavailable' | transloco }}</span> }
                }
              </dd>
              <dt>{{ 'psych.schedule.format' | transloco }}</dt><dd>{{ 'psych.format.' + b.format | transloco }}</dd>
              <dt>{{ 'psych.schedule.status' | transloco }}</dt><dd>{{ 'psych.bookingStatus.' + b.status | transloco }}</dd>
            </dl>
            @if (b.status === 'booked' && b.format === 'online') {
              <div class="row">
                <ui-form-field #ml [label]="'psych.schedule.meetingLink' | transloco" [hint]="b.hasMeetingLink ? ('psych.schedule.linkSet' | transloco) : ''">
                  <input [id]="ml.controlId" type="url" placeholder="https://" (input)="link.set($any($event.target).value)" data-test="meeting-link" />
                </ui-form-field>
                <button uiButton type="button" [disabled]="!link().trim()" (click)="saveLink(b.id)" data-test="save-link">{{ 'psych.schedule.saveLink' | transloco }}</button>
              </div>
            }
            <div class="row">
              <button uiButton variant="primary" type="button" (click)="openCard(b.id, b.consultationId)" data-test="open-card">{{ 'psych.schedule.openCard' | transloco }}</button>
              @if (b.status === 'booked') {
                @if (isFuture(it.startsAt)) {
                  <button uiButton type="button" (click)="moving.set(it)" data-test="move-booking">{{ 'psych.move.open' | transloco }}</button>
                }
                <button uiButton type="button" (click)="noShow(b.id)" data-test="no-show">{{ 'psych.schedule.noShow' | transloco }}</button>
                <button uiButton variant="danger" type="button" (click)="pending.set({ kind: 'cancel', item: it })" data-test="cancel-booking">{{ 'psych.schedule.cancelBooking' | transloco }}</button>
              }
            </div>
          } @else if (it.slotStatus === 'open') {
            <div class="row">
              <button uiButton variant="danger" type="button" (click)="pending.set({ kind: 'delete', item: it })" data-test="delete-slot">{{ 'psych.schedule.deleteSlot' | transloco }}</button>
            </div>
          }
        </section>
      }
    }

    @if (dialog(); as mode) {
      <app-slot-dialog [mode]="mode" [staffId]="staffParam()" (closed)="dialog.set(null)" (saved)="dialog.set(null); load()" />
    }
    @if (moving(); as it) {
      <app-move-booking [bookingId]="it.booking!.id" [startsAt]="it.startsAt" (closed)="moving.set(null)" (saved)="moving.set(null); load()" />
    }
    @if (pending(); as p) {
      <ui-dialog [title]="(p.kind === 'cancel' ? 'psych.schedule.cancelTitle' : 'psych.schedule.deleteTitle') | transloco"
                 [closeLabel]="'app.close' | transloco" (closed)="pending.set(null)">
        <p>{{ (p.kind === 'cancel' ? 'psych.schedule.cancelText' : 'psych.schedule.deleteText') | transloco }}</p>
        <ng-container uiDialogActions>
          <button uiButton type="button" (click)="pending.set(null)">{{ 'app.cancel' | transloco }}</button>
          <button uiButton variant="danger" type="button" (click)="confirm(p)" data-test="confirm-action">{{ 'app.yes' | transloco }}</button>
        </ng-container>
      </ui-dialog>
    }
  `,
  styles: `${PSYCH_STYLES}
    .week { display: grid; grid-template-columns: repeat(7, minmax(0, 1fr)); gap: 8px; align-items: start; }
    .col { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 8px; display: flex; flex-direction: column; gap: 6px; min-height: 120px; }
    .col.today { border-color: var(--ui-acc); }
    .col h3 { font-size: 12px; font-weight: 600; text-transform: capitalize; }
    .item { text-align: left; border: 1px solid var(--ui-line); background: var(--ui-bg-2); border-radius: 7px; padding: 6px 8px; display: flex; flex-direction: column; gap: 2px; cursor: pointer; font: 12px var(--ui-sans); }
    .item.booked { background: var(--ui-acc-2); border-color: var(--ui-acc-3); }
    .item.blocked { opacity: 0.55; }
    .item.sel { box-shadow: var(--ui-focus); }
    .t { font-weight: 600; } .who { word-break: break-word; }
    .panel { margin-top: 16px; max-width: 640px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PsychSchedule implements OnInit {
  private readonly api = inject(PsychologyService);
  private readonly router = inject(Router);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly todayYmd = kyivToday();
  protected readonly monday = signal(weekStart(kyivToday()));
  protected readonly items = signal<ScheduleItemDto[]>([]);
  protected readonly team = signal<TeamMemberDto[]>([]);
  protected readonly staffId = signal<string | null>(null);
  private readonly myId = signal<string | null>(null);
  protected readonly sel = signal<ScheduleItemDto | null>(null);
  /** Ім'я клієнта лише за явним запитом (F-106): один виклик з журналом доступу; закриття панелі його забуває. */
  protected readonly revealed = signal<string | null>(null);
  protected readonly revealing = signal(false);
  protected readonly revealFailed = signal(false);

  protected select(it: ScheduleItemDto | null): void {
    this.sel.set(it);
    this.revealed.set(null);
    this.revealFailed.set(false);
    this.revealing.set(false);
  }

  protected revealName(clientId: string): void {
    if (this.revealing() || this.revealed()) return;
    const slot = this.sel()?.slotId;
    this.revealing.set(true);
    this.revealFailed.set(false);
    this.api.readPsychClientName({ id: clientId }, new HttpContext().set(SILENT_ERRORS, true)).subscribe({
      next: (n) => { if (this.sel()?.slotId === slot) { this.revealed.set(n.fullName); } this.revealing.set(false); },
      // 403/503: ім'я лишається прихованим.
      error: () => { this.revealing.set(false); this.revealFailed.set(true); },
    });
  }
  protected readonly dialog = signal<'slot' | 'pattern' | null>(null);
  protected readonly pending = signal<Pending>(null);
  protected readonly moving = signal<ScheduleItemDto | null>(null);
  protected readonly isFuture = (at: string): boolean => new Date(at).getTime() > Date.now();
  protected readonly unavailable = signal(false);
  protected readonly link = signal('');

  protected readonly hm = kyivHm;
  protected readonly day = kyivDayShort;
  protected readonly tone = (s: string) => BOOKING_TONE[s] ?? 'neutral';
  /** Слоти колеги задаються явно лише коли обрано не себе. */
  protected readonly staffParam = computed(() => (this.staffId() && this.staffId() !== this.myId() ? this.staffId() : null));
  protected readonly weekLabel = computed(() => `${kyivDayShort(kyivInstant(this.monday()))} – ${kyivDayShort(kyivInstant(addDays(this.monday(), 6)))}`);
  protected readonly dayList = computed(() => {
    const m = this.monday();
    return Array.from({ length: 7 }, (_, i) => {
      const ymd = addDays(m, i);
      const items = this.items().filter((it) => kyivYmd(it.startsAt) === ymd).sort((a, b) => a.startsAt.localeCompare(b.startsAt));
      return { ymd, label: kyivDayShort(kyivInstant(ymd, '12:00')), items };
    });
  });

  ngOnInit(): void {
    this.api.listPsychTeam().subscribe({ next: (t) => this.team.set(t), error: () => undefined });
    this.load();
  }

  protected load(): void {
    const m = this.monday();
    const staffId = this.staffId();
    this.select(null);
    this.api.getPsychSchedule({
      from: kyivInstant(m).toISOString(), to: kyivInstant(addDays(m, 7)).toISOString(), ...(staffId ? { staffId } : {}),
    }).subscribe({
      next: (r) => {
        this.items.set(r.items);
        if (!staffId) this.myId.set(r.staffId);
        this.staffId.set(r.staffId);
      },
      error: (e) => this.unavailable.set(isUnavailable(e)),
    });
  }

  protected shift(days: number): void { this.monday.set(addDays(this.monday(), days)); this.load(); }
  protected today(): void { this.monday.set(weekStart(kyivToday())); this.load(); }
  protected pickStaff(id: string): void { this.staffId.set(id); this.load(); }

  protected confirm(p: NonNullable<Pending>): void {
    this.pending.set(null);
    const done = (key: string) => { this.toast.success(this.i18n.translate(key)); this.load(); };
    if (p.kind === 'cancel' && p.item.booking) this.api.cancelPsychBookingByStaff({ id: p.item.booking.id }).subscribe({ next: () => done('psych.schedule.cancelled'), error: () => this.load() });
    else this.api.deletePsychSlot({ id: p.item.slotId }).subscribe({ next: () => done('psych.schedule.deleted'), error: () => this.load() });
  }

  protected noShow(id: string): void {
    this.api.markPsychBookingNoShow({ id }).subscribe({ next: () => this.load(), error: () => this.load() });
  }

  protected saveLink(id: string): void {
    this.api.setPsychMeetingLink({ id, body: { link: trimOrNull(this.link()) } }).subscribe({
      next: () => { this.toast.success(this.i18n.translate('psych.schedule.linkSaved')); this.link.set(''); this.load(); },
    });
  }

  protected openCard(bookingId: string, consultationId: string | null): void {
    if (consultationId) { void this.router.navigate(['/psych/consultations', consultationId]); return; }
    this.api.createPsychConsultation({ body: { bookingId, clientId: null, personId: null, manualClient: null, format: null, startsAt: null } })
      .subscribe((c) => void this.router.navigate(['/psych/consultations', c.id]));
  }
}
