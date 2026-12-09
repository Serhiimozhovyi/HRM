import { TestBed } from '@angular/core/testing';
import { UiAiBadge } from './ai-badge';

describe('UiAiBadge', () => {
  it('показує «AI» і підказку з моделлю', async () => {
    const f = TestBed.createComponent(UiAiBadge);
    f.componentRef.setInput('tooltip', 'Пропозиція AI · модель · 09.12.2026');
    await f.whenStable();
    const el: HTMLElement = f.nativeElement;
    expect(el.textContent).toContain('AI');
    expect(el.getAttribute('title')).toContain('Пропозиція AI');
  });
});
