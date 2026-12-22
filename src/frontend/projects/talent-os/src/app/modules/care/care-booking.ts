import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal, ElementRef, Injector, afterNextRender } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { ConsentDto, FreeSlotDto, PsychologyService, PublicStaffDto } from 'api';
import { UiButton, UiEmptyState, UiFormField, UiPageHeader, UiToastService } from 'ui';
import { PSYCH_STYLES, isUnavailable, kyivDayLong, kyivHm, kyivInstant, kyivToday, kyivYmd, addDays, trimOrNull } from '../psych/psych-common';
import { PsychFeatures } from '../psych/psych-features';
import { PsychUnavailable } from '../psych/psych-unavailable';

const HORIZON_DAYS = 30;
const OTHERS_LIMIT = 8;

/**
 * Запис на консультацію (екран 04 прототипу без БСТ, вебінарів і бібліотеки): згода, спеціаліст, формат, вільний слот, опис запиту.
 * Із `?reschedule=<id>` працює як перенесення наявного запису (згода й опис не потрібні). Дані не зберігаються на клієнті.
 */
@Component({
  selector: 'app-care-booking',
  imports: [TranslocoPipe, UiPageHeader, UiButton, UiFormField, UiEmptyState, RouterLink, PsychUnavailable],
  template: `
    <ui-page-header [title]="(rescheduleId() ? 'care.booking.rescheduleTitle' : 'care.booking.title') | transloco"
                    [subtitle]="'care.booking.subtitle' | transloco">
      @if (features.groupsOn()) {
        <a uiButton routerLink="/care/groups" data-test="to-groups">{{ 'care.nav.groups' | transloco }}</a>
      }
      @if (features.materialsOn()) {
        <a uiButton routerLink="/care/materials" data-test="to-materials">{{ 'care.nav.materials' | transloco }}</a>
      }
      <a uiButton routerLink="/care/bookings" data-test="to-bookings">{{ 'care.nav.bookings' | transloco }}</a>
    </ui-page-header>

    @if (unavailable()) {
      <app-psych-unavailable />
    } @else {
      <div class="stack form-wide">
        <div class="notice" data-test="privacy-note">{{ 'care.privacy' | transloco }}</div>

        @if (loaded() && staff().length === 0) {
          <ui-empty-state icon="users" [title]="'care.booking.noStaff' | transloco" />
        } @else {
          <section class="card" data-test="step-staff">
            <h2>1. {{ 'care.booking.stepStaff' | transloco }}</h2>
            <ul class="list">
              @for (s of staff(); track s.id) {
                <li>
                  <label class="row grow">
                    <input type="radio" name="staff" [value]="s.id" [checked]="staffId() === s.id" (change)="pickStaff(s)" data-test="staff-option" />
                    <span><strong>{{ s.name }}</strong>
                      @if (nearestOf(s.id); as n) { <span class="ui-mute small" data-test="nearest-hint"> · {{ 'care.booking.nearest' | transloco }}: {{ dayLong(n) }}, {{ hm(n) }}</span> }
                      @if (s.officeLocation) { <span class="ui-mute small"> · {{ s.officeLocation }}</span> }
                      @if (s.about) { <br /><span class="ui-mute small">{{ s.about }}</span> }
                    </span>
                  </label>
                </li>
              }
            </ul>
          </section>

          @if (selected(); as st) {
            <section class="card" data-test="step-format">
              <h2>2. {{ 'care.booking.stepFormat' | transloco }}</h2>
              <div class="row">
                @for (f of st.formats; track f) {
                  <label class="row"><input type="radio" name="format" [value]="f" [checked]="format() === f" (change)="pickFormat(f)" data-test="format-option" />
                    {{ 'psych.format.' + f | transloco }}</label>
                }
              </div>
            </section>

            @if (format()) {
              <section class="card" data-test="step-slot">
                <h2>3. {{ 'care.booking.stepSlot' | transloco }}</h2>
                @if (days().length === 0) {
                  <p class="ui-mute" data-test="no-slots">{{ 'care.booking.noSlots' | transloco }}</p>
                  @if (otherSlots() === null) {
                    <button uiButton type="button" [disabled]="otherLoading()" (click)="showNearestOthers()" data-test="show-others">
                      {{ 'care.booking.showOthers' | transloco }}</button>
                  } @else if (otherSlots()!.length === 0) {
                    <p class="ui-mute" data-test="no-others">{{ 'care.booking.noOthers' | transloco }}</p>
                  } @else {
                    <div data-test="others" class="stack">
                      <p class="ui-mute small">{{ 'care.booking.othersHint' | transloco }}</p>
                      <ul class="list">
                        @for (o of otherSlots(); track o.id) {
                          <li class="row">
                            <span class="grow"><strong>{{ o.staffName }}</strong> · {{ dayLong(o.startsAt) }}, {{ hm(o.startsAt) }}</span>
                            <button uiButton type="button" (click)="chooseOther(o)" data-test="other-slot">{{ 'care.booking.chooseOther' | transloco }}</button>
                          </li>
                        }
                      </ul>
                    </div>
                  }
                }
                @for (d of days(); track d.ymd) {
                  <div class="day">
                    <h3>{{ d.label }}</h3>
                    <div class="row">
                      @for (sl of d.slots; track sl.id) {
                        <button type="button" class="slot" [class.on]="slotId() === sl.id" (click)="pickSlot(sl.id)" data-test="slot-option">{{ hm(sl.startsAt) }}</button>
                      }
                    </div>
                  </div>
                }
              </section>
            }

            @if (slotId()) {
              <span class="next" aria-hidden="true"></span>
              @if (!rescheduleId()) {
                <section class="card" data-test="step-request">
                  <h2>4. {{ 'care.booking.stepRequest' | transloco }}</h2>
                  <ui-form-field #rq [label]="'care.booking.request' | transloco" [hint]="'care.booking.requestHint' | transloco">
                    <textarea [id]="rq.controlId" maxlength="2000" (input)="request.set($any($event.target).value)" data-test="request"></textarea>
                  </ui-form-field>
                </section>
                @if (consent(); as c) {
                  <section class="card" data-test="step-consent">
                    <h2>5. {{ 'care.booking.stepConsent' | transloco }}</h2>
                    <p class="consent-text" data-test="consent-text">{{ c.text }}</p>
                    <label class="row"><input type="checkbox" [checked]="accepted()" (change)="accepted.set($any($event.target).checked)" data-test="consent-check" />
                      {{ 'care.booking.consentAccept' | transloco }}</label>
                  </section>
                }
              }
              <div class="row">
                <button uiButton variant="primary" type="button" [disabled]="!canSubmit()" (click)="submit()" data-test="confirm">
                  {{ (rescheduleId() ? 'care.booking.reschedule' : 'care.booking.confirm') | transloco }}</button>
                <a uiButton variant="ghost" routerLink="/care/bookings">{{ 'app.cancel' | transloco }}</a>
              </div>
            }
          }
        }
      </div>
    }
  `,
  styles: `${PSYCH_STYLES}
    .form-wide { max-width: 760px; }
    .day { display: flex; flex-direction: column; gap: 6px; margin-bottom: 6px; }
    .slot { border: 1px solid var(--ui-line); background: var(--ui-bg); border-radius: 7px; padding: 5px 12px; cursor: pointer; font: 500 13px var(--ui-sans); }
    .slot:hover { background: var(--ui-bg-3); }
    .slot.on { border-color: var(--ui-acc); background: var(--ui-acc-2); color: var(--ui-acc); }
    .consent-text { font-size: 13px; color: var(--ui-ink-2); white-space: pre-line; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CareBooking implements OnInit {
  private readonly api = inject(PsychologyService);
  protected readonly features = inject(PsychFeatures);
  private readonly router = inject(Router);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly route = inject(ActivatedRoute);

  protected readonly rescheduleId = signal<string | null>(null);
  protected readonly staff = signal<PublicStaffDto[]>([]);
  protected readonly consent = signal<ConsentDto | null>(null);
  protected readonly loaded = signal(false);
  protected readonly unavailable = signal(false);
  protected readonly staffId = signal<string | null>(null);
  protected readonly format = signal<string | null>(null);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  private readonly injector = inject(Injector);
  protected readonly slots = signal<FreeSlotDto[]>([]);
  protected readonly slotId = signal<string | null>(null);
  protected readonly request = signal('');
  protected readonly accepted = signal(false);
  protected readonly submitting = signal(false);
  /** Найближчі вільні слоти інших спеціалістів у вибраному форматі; `null` — працівник ще не просив їх показати. */
  protected readonly otherSlots = signal<FreeSlotDto[] | null>(null);
  protected readonly otherLoading = signal(false);
  private readonly nearestByStaff = signal<Map<string, string>>(new Map());

  protected readonly selected = computed(() => this.staff().find((s) => s.id === this.staffId()) ?? null);
  protected readonly days = computed(() => {
    const byDay = new Map<string, FreeSlotDto[]>();
    for (const s of this.slots()) {
      const k = kyivYmd(s.startsAt);
      byDay.set(k, [...(byDay.get(k) ?? []), s]);
    }
    return [...byDay.entries()].sort(([a], [b]) => a.localeCompare(b)).map(([ymd, slots]) => ({ ymd, label: kyivDayLong(slots[0].startsAt), slots }));
  });
  protected readonly canSubmit = computed(() =>
    !this.submitting() && !!this.slotId() && !!this.format() && (this.rescheduleId() !== null || this.accepted()));

  protected readonly hm = kyivHm;
  protected readonly dayLong = kyivDayLong;
  protected readonly nearestOf = (id: string): string | null => this.nearestByStaff().get(id) ?? null;

  ngOnInit(): void {
    void this.features.load();
    const reschedule = this.route.snapshot.queryParamMap.get('reschedule');
    this.rescheduleId.set(reschedule);
    this.api.listPsychStaffPublic().subscribe({
      next: (s) => { this.staff.set(s); this.loaded.set(true); if (s.length === 1) this.pickStaff(s[0]); },
      error: (e) => { this.loaded.set(true); this.unavailable.set(isUnavailable(e)); },
    });
    this.api.listPsychFreeSlots({ from: new Date().toISOString(), to: this.horizonEnd() }).subscribe({
      next: (all) => {
        const m = new Map<string, string>();
        for (const sl of [...all].sort((a, b) => a.startsAt.localeCompare(b.startsAt))) if (!m.has(sl.staffId)) m.set(sl.staffId, sl.startsAt);
        this.nearestByStaff.set(m);
      },
      error: () => undefined,
    });
    if (!reschedule) this.api.getPsychConsent().subscribe({ next: (c) => this.consent.set(c), error: () => undefined });
  }

  /** Наступний крок з'являється під списком часу, часто за краєм екрана — прокручуємо до нього. */
  protected pickSlot(id: string): void {
    this.slotId.set(id);
    afterNextRender(() => this.host.querySelector('.next')?.scrollIntoView?.({ block: 'start', behavior: 'smooth' }), { injector: this.injector });
  }

  protected pickStaff(s: PublicStaffDto): void {
    this.staffId.set(s.id);
    this.slotId.set(null);
    this.slots.set([]);
    this.otherSlots.set(null);
    this.format.set(s.formats.length === 1 ? s.formats[0] : null);
    if (this.format()) this.loadSlots();
  }

  protected pickFormat(f: string): void {
    this.format.set(f);
    this.slotId.set(null);
    this.otherSlots.set(null);
    this.loadSlots();
  }

  private horizonEnd(): string {
    return kyivInstant(addDays(kyivToday(), HORIZON_DAYS), '23:59').toISOString();
  }

  /** Найближчий вільний час інших спеціалістів у тому ж форматі; спеціаліста не змінюємо, доки працівник не обере слот сам. */
  protected showNearestOthers(): void {
    const format = this.format();
    const current = this.staffId();
    if (!format) return;
    this.otherLoading.set(true);
    this.api.listPsychFreeSlots({ format, from: new Date().toISOString(), to: this.horizonEnd() }).subscribe({
      next: (all) => {
        this.otherLoading.set(false);
        this.otherSlots.set(all.filter((x) => x.staffId !== current && x.formats.includes(format))
          .sort((a, b) => a.startsAt.localeCompare(b.startsAt)).slice(0, OTHERS_LIMIT));
      },
      error: (e) => { this.otherLoading.set(false); this.unavailable.set(isUnavailable(e)); },
    });
  }

  /** Явний вибір працівника: перемикаємо спеціаліста на власника слота, формат зберігаємо. */
  protected chooseOther(o: FreeSlotDto): void {
    this.staffId.set(o.staffId);
    this.otherSlots.set(null);
    this.slots.set([o]);
    this.slotId.set(o.id);
    this.loadSlots();
  }

  private loadSlots(): void {
    const staffId = this.staffId();
    const format = this.format();
    if (!staffId || !format) return;
    this.api.listPsychFreeSlots({ staffId, format, from: new Date().toISOString(), to: this.horizonEnd() }).subscribe({ next: (s) => this.slots.set(s), error: (e) => this.unavailable.set(isUnavailable(e)) });
  }

  protected submit(): void {
    const slotId = this.slotId();
    const format = this.format();
    if (!this.canSubmit() || !slotId || !format) return;
    this.submitting.set(true);
    const slot = this.slots().find((s) => s.id === slotId);
    const done = () => {
      const when = slot ?? null;
      this.toast.success(this.i18n.translate('care.booking.done'), when ? this.summary(when.startsAt, format) : undefined);
      void this.router.navigate(['/care/bookings']);
    };
    const reschedule = this.rescheduleId();
    const failed = () => { this.submitting.set(false); this.slotId.set(null); this.loadSlots(); };
    if (reschedule) {
      this.api.reschedulePsychBooking({ id: reschedule, body: { slotId } }).subscribe({ next: done, error: failed });
    } else {
      this.api.createPsychBooking({
        body: { slotId, format, request: trimOrNull(this.request()), consentVersion: this.consent()?.version ?? 1 },
      }).subscribe({ next: done, error: failed });
    }
  }

  private summary(startsAt: string, format: string): string {
    return this.i18n.translate('care.summary', {
      date: new Intl.DateTimeFormat('uk-UA', { timeZone: 'Europe/Kyiv', day: '2-digit', month: '2-digit', year: 'numeric' }).format(new Date(startsAt)),
      time: kyivHm(startsAt), format: this.i18n.translate(`psych.formatShort.${format}`),
    });
  }
}
