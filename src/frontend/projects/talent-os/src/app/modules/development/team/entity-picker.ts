import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, inject, input, model, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { TranslocoPipe } from '@jsverse/transloco';
import { Observable, Subject, catchError, debounce, map, of, switchMap, tap, timer } from 'rxjs';
import { UiButton } from 'ui';
import { PickOption } from './dev-common';

/** Вибір одного запису пошуком: людина, курс, програма. Обране видно рядком із кнопкою «Змінити». */
@Component({
  selector: 'app-entity-picker',
  imports: [TranslocoPipe, UiButton],
  template: `
    @if (value(); as v) {
      <div class="chosen" data-test="picked"><span class="grow">{{ v.label }}@if (v.hint) { <small>{{ v.hint }}</small> }</span>
        <button uiButton size="sm" variant="ghost" type="button" [id]="inputId()" (click)="reset()" data-test="pick-change">{{ 'devTeam.pick.change' | transloco }}</button></div>
    } @else {
      <input type="search" [id]="inputId()" autocomplete="off" [placeholder]="placeholder()" (input)="type($any($event.target).value)" data-test="pick-q" />
      @if (options(); as list) {
        <ul>
          @for (o of list; track o.id) {
            <li><button type="button" (click)="value.set(o)" data-test="pick-option">{{ o.label }}@if (o.hint) { <small>{{ o.hint }}</small> }</button></li>
          } @empty { <li class="note" role="status">{{ (failed() ? 'devTeam.pick.failed' : 'devTeam.pick.none') | transloco }}</li> }
        </ul>
      } @else if (loading()) { <p class="note">{{ 'app.loading' | transloco }}</p> }
    }
  `,
  styles: `
    :host { display: block; }
    input { width: 100%; }
    ul { list-style: none; margin: 4px 0 0; padding: 0; max-height: 220px; overflow: auto; border: 1px solid var(--ui-line); border-radius: var(--ui-r); }
    li button { width: 100%; padding: 6px 10px; border: 0; background: none; color: inherit; font: inherit; font-size: 13px; text-align: left; cursor: pointer; }
    li button:hover { background: var(--ui-hover); }
    small { display: block; color: var(--ui-mute); font-size: 12px; }
    .note { margin: 4px 0 0; padding: 6px 10px; color: var(--ui-mute); font-size: 13px; }
    .chosen { display: flex; gap: 8px; align-items: center; font-size: 13px; }
    .grow { flex: 1; min-width: 0; overflow-wrap: anywhere; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class EntityPicker implements OnInit {
  readonly search = input.required<(q: string) => Observable<PickOption[]>>();
  /** З якої довжини шукати; 0 — перелік видно одразу. */
  readonly min = input(2);
  readonly inputId = input('');
  readonly placeholder = input('');
  readonly value = model<PickOption | null>(null);

  protected readonly options = signal<PickOption[] | null>(null);
  protected readonly loading = signal(false);
  protected readonly failed = signal(false);
  private readonly terms = new Subject<{ q: string; wait: number }>();
  private readonly destroyRef = inject(DestroyRef);

  ngOnInit(): void {
    this.terms.pipe(
      debounce((t) => (t.wait ? timer(t.wait) : of(0))),
      tap((t) => { this.failed.set(false); this.loading.set(t.q.length >= this.min()); }),
      switchMap(({ q }) => (q.length < this.min() ? of(null)
        : this.search()(q).pipe(map((x): PickOption[] | null => x), catchError(() => { this.failed.set(true); return of([]); })))),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe((o) => { this.options.set(o); this.loading.set(false); });
    this.start();
  }

  protected type(q: string): void { this.terms.next({ q: q.trim(), wait: 250 }); }
  protected reset(): void { this.value.set(null); this.options.set(null); this.start(); }
  private start(): void { if (this.min() === 0 && !this.value()) this.terms.next({ q: '', wait: 0 }); }
}
