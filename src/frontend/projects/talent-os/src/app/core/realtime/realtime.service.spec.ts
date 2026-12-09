import { TestBed } from '@angular/core/testing';
import { HubConnection } from '@microsoft/signalr';
import { HUB_FACTORY, RealtimeService } from './realtime.service';

class FakeHub {
  handlers = new Map<string, (...a: unknown[]) => void>();
  reconnecting?: () => void; reconnected?: () => void; closed?: () => void;
  start = vi.fn().mockResolvedValue(undefined);
  stop = vi.fn().mockResolvedValue(undefined);
  on(name: string, fn: (...a: unknown[]) => void) { this.handlers.set(name, fn); }
  onreconnecting(fn: () => void) { this.reconnecting = fn; }
  onreconnected(fn: () => void) { this.reconnected = fn; }
  onclose(fn: () => void) { this.closed = fn; }
}

describe('RealtimeService', () => {
  const hubs: FakeHub[] = [];
  const factory = vi.fn((url: string, xsrf: string | null) => { void url; void xsrf; const h = new FakeHub(); hubs.push(h); return h as unknown as HubConnection; });

  beforeEach(() => {
    hubs.length = 0;
    factory.mockClear();
    document.cookie = 'XSRF-TOKEN=tok%3D1';
    TestBed.configureTestingModule({ providers: [{ provide: HUB_FACTORY, useValue: factory }] });
  });
  afterEach(() => { vi.useRealTimers(); document.cookie = 'XSRF-TOKEN=; expires=Thu, 01 Jan 1970 00:00:00 GMT'; });

  it('підключається до /hubs/app із X-XSRF-TOKEN з cookie й ставить connected', async () => {
    const svc = TestBed.inject(RealtimeService);
    svc.start();
    svc.start(); // ідемпотентно
    await vi.waitFor(() => expect(svc.connected()).toBe(true));
    expect(factory).toHaveBeenCalledTimes(1);
    expect(factory).toHaveBeenCalledWith('/hubs/app', 'tok=1');
  });

  it('пересилає aiTaskUpdated та inboxChanged у потоки', async () => {
    const svc = TestBed.inject(RealtimeService);
    const tasks: unknown[] = [];
    let inbox = 0;
    svc.aiTaskUpdated$.subscribe((e) => tasks.push(e));
    svc.inboxChanged$.subscribe(() => inbox++);
    svc.start();
    await vi.waitFor(() => expect(svc.connected()).toBe(true));
    const evt = { taskId: 't1', type: 'recruiting.shortlist', status: 'completed', subjectType: 'vacancy', subjectId: 'v1' };
    hubs[0].handlers.get('aiTaskUpdated')!(evt);
    hubs[0].handlers.get('inboxChanged')!();
    expect(tasks).toEqual([evt]);
    expect(inbox).toBe(1);
  });

  it('при втраті й відновленні з\'єднання перемикає connected і сповіщає про перепідключення', async () => {
    const svc = TestBed.inject(RealtimeService);
    let reconnects = 0;
    svc.reconnected$.subscribe(() => reconnects++);
    svc.start();
    await vi.waitFor(() => expect(svc.connected()).toBe(true));
    hubs[0].reconnecting!();
    expect(svc.connected()).toBe(false);
    hubs[0].reconnected!();
    expect(svc.connected()).toBe(true);
    expect(reconnects).toBe(1);
  });

  it('хаб недоступний: connected = false, повтор із новим з\'єднанням', async () => {
    vi.useFakeTimers();
    factory.mockImplementationOnce(() => { const h = new FakeHub(); h.start.mockRejectedValue(new Error('down')); hubs.push(h); return h as unknown as HubConnection; });
    const svc = TestBed.inject(RealtimeService);
    svc.start();
    await vi.advanceTimersByTimeAsync(0);
    expect(svc.connected()).toBe(false);
    await vi.advanceTimersByTimeAsync(2_100);
    expect(factory).toHaveBeenCalledTimes(2);
    expect(svc.connected()).toBe(true);
  });
});
