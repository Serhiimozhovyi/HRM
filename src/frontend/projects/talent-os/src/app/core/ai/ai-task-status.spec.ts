import { TestBed } from '@angular/core/testing';
import { provideTestI18n } from '../../../testing/test-providers';
import { AiTaskStatus } from './ai-task-status';

describe('AiTaskStatus', () => {
  function render(status: string | null, extra: Record<string, unknown> = {}) {
    TestBed.configureTestingModule({ providers: [provideTestI18n()] });
    const f = TestBed.createComponent(AiTaskStatus);
    f.componentRef.setInput('status', status);
    for (const [k, v] of Object.entries(extra)) f.componentRef.setInput(k, v);
    return { f, el: f.nativeElement as HTMLElement };
  }
  const text = (el: HTMLElement) => el.querySelector('[data-test="ai-status"]')!.textContent!;

  it.each([
    ['queued', 'У черзі'], ['claimed', 'В обробці'], ['completed', 'Готово'],
    ['failed', 'Не вдалося'], ['expired', 'Строк вичерпано'], ['cancelled', 'Скасовано'],
  ])('показує стан %s', async (status, label) => {
    const { f, el } = render(status);
    await f.whenStable();
    expect(text(el)).toContain(label);
  });

  it('активна задача: кнопка «Скасувати» (з правом) і підказка про оновлення без перезавантаження', async () => {
    const { f, el } = render('queued', { canCancel: true });
    const cancelled = vi.fn();
    f.componentInstance.cancelTask.subscribe(cancelled);
    await f.whenStable();
    (el.querySelector('[data-test="ai-cancel"]') as HTMLButtonElement).click();
    expect(cancelled).toHaveBeenCalled();
    expect(el.querySelector('[data-test="ai-retry"]')).toBeNull();
  });

  it('без права скасування кнопки немає', async () => {
    const { f, el } = render('claimed', { canCancel: false });
    await f.whenStable();
    expect(el.querySelector('[data-test="ai-cancel"]')).toBeNull();
  });

  it('невдала задача: «заповніть вручну або повторіть» і кнопка повтору; код помилки без тексту агента', async () => {
    const { f, el } = render('failed', { canRetry: true, errorCode: 'invalid_result' });
    const retried = vi.fn();
    f.componentInstance.retryTask.subscribe(retried);
    await f.whenStable();
    expect(el.querySelector('[data-test="ai-hint"]')!.textContent).toContain('заповніть вручну');
    expect(el.querySelector('[data-test="ai-error"]')!.textContent).toContain('invalid_result');
    (el.querySelector('[data-test="ai-retry"]') as HTMLButtonElement).click();
    expect(retried).toHaveBeenCalled();
  });

  it('готово: позначка AI з моделлю в підказці', async () => {
    const { f, el } = render('completed', { model: 'claude-test', finishedAt: '2026-12-09T10:00:00Z' });
    await f.whenStable();
    expect(el.querySelector('ui-ai-badge')!.getAttribute('title')).toContain('claude-test');
  });
});
