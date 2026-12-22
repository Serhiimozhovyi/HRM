import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { OffboardingService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { LeaveIntents } from './leave-intents';
import { MyLeaveIntent } from './my-leave-intent';

const $ = (id: string) => document.querySelector<HTMLElement>(`[data-test="${id}"]`);
const text = (id: string) => ($(id)?.textContent ?? '').replace(/\s+/g, ' ').trim();

async function render<T>(component: new () => T, api: Record<string, unknown>, query: Record<string, string> = {}) {
  TestBed.configureTestingModule({
    providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(['offboarding.intent.read']), { provide: OffboardingService, useValue: api },
      { provide: ActivatedRoute, useValue: { queryParamMap: of(convertToParamMap(query)) } }],
  });
  const fixture = TestBed.createComponent(component);
  const settle = async () => { await fixture.whenStable(); fixture.detectChanges(); await fixture.whenStable(); };
  await settle();
  return { fixture, settle };
}

describe('Конфіденційно до HR', () => {
  it('до надсилання видно, хто прочитає; без HR-партнера надіслати не можна', async () => {
    const submitLeaveIntent = vi.fn(() => of({ current: { status: 'new', submittedAt: '2026-12-22T10:00:00Z', plannedOn: null, message: null }, recipients: ['Вигадана Партнерка'] }));
    const { settle } = await render(MyLeaveIntent, { getMyLeaveIntent: () => of({ current: null, recipients: ['Вигадана Партнерка'] }), submitLeaveIntent });
    expect(text('intent-recipients')).toContain('Вигадана Партнерка');
    $('intent-send')!.click();
    await settle();
    expect(submitLeaveIntent).toHaveBeenCalledWith({ body: { message: null, plannedOn: null } }, expect.anything());
    expect($('intent-withdraw')).not.toBeNull();
    TestBed.resetTestingModule();
    await render(MyLeaveIntent, { getMyLeaveIntent: () => of({ current: null, recipients: [] }) });
    expect($('intent-nobody')).not.toBeNull();
    expect($('intent-send')).toBeNull();
  });

  it('вимкнений канал пояснено', async () => {
    await render(MyLeaveIntent, { getMyLeaveIntent: () => throwError(() => new HttpErrorResponse({ status: 404 })) });
    expect($('intent-off')).not.toBeNull();
  });
});

describe('Конфіденційні звернення HR-партнера', () => {
  const row = { id: 'i1', fullName: 'Вигаданий Працівник', positionName: 'Агроном', departmentName: 'Полтава', status: 'new', submittedAt: '2026-12-22T10:00:00Z', plannedOn: null, takenByName: null, outcome: null, closedAt: null };

  it('список без тексту звернення; картка відкривається за адресою', async () => {
    const getLeaveIntent = vi.fn(() => of({ intent: row, message: 'Шукаю іншу роботу', note: null }));
    await render(LeaveIntents, { listLeaveIntents: () => of([row]), getLeaveIntent });
    expect(text('intents')).toContain('Вигаданий Працівник');
    expect(getLeaveIntent).not.toHaveBeenCalled();
    TestBed.resetTestingModule();
    await render(LeaveIntents, { listLeaveIntents: () => of([row]), getLeaveIntent }, { id: 'i1' });
    expect(text('intent-body')).toBe('Шукаю іншу роботу');
    expect(($('intent-close') as HTMLButtonElement).disabled).toBe(true);
  });
});
