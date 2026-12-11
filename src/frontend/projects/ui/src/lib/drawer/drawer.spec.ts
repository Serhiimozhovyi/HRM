import { TestBed } from '@angular/core/testing';
import { UiDrawer } from './drawer';

describe('UiDrawer', () => {
  function render(position: string | null = '2 з 3') {
    const f = TestBed.createComponent(UiDrawer);
    f.componentRef.setInput('title', 'Олена Тест');
    f.componentRef.setInput('position', position);
    f.componentRef.setInput('canPrev', true);
    f.componentRef.setInput('canNext', true);
    return f;
  }

  const press = (el: HTMLElement, key: string) => el.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true }));

  it('показує заголовок, позицію і закривається по Esc', async () => {
    const f = render();
    await f.whenStable();
    const el: HTMLElement = f.nativeElement;
    let closed = 0;
    f.componentInstance.closed.subscribe(() => closed++);
    expect(el.querySelector('h2')?.textContent).toContain('Олена Тест');
    expect(el.querySelector('[data-test="drawer-pos"]')?.textContent).toContain('2 з 3');
    press(el.querySelector('[data-test="drawer"]')!, 'Escape');
    expect(closed).toBe(1);
  });

  it('J/K гортають записи, але не з поля введення', async () => {
    const f = render();
    await f.whenStable();
    const el: HTMLElement = f.nativeElement;
    const calls: string[] = [];
    f.componentInstance.next.subscribe(() => calls.push('next'));
    f.componentInstance.prev.subscribe(() => calls.push('prev'));
    const panel = el.querySelector('[data-test="drawer"]')!;
    press(panel as HTMLElement, 'j');
    press(panel as HTMLElement, 'k');
    const input = document.createElement('textarea');
    panel.querySelector('.body')!.appendChild(input);
    press(input, 'j');
    expect(calls).toEqual(['next', 'prev']);
  });

  it('без позиції стрілок немає', async () => {
    const f = render(null);
    await f.whenStable();
    expect((f.nativeElement as HTMLElement).querySelector('[data-test="drawer-next"]')).toBeNull();
  });
});
