import { TestBed } from '@angular/core/testing';
import { UiToastService } from './toast';

describe('UiToastService', () => {
  it('однакове сповіщення замінює попереднє, у стопці не більше чотирьох', () => {
    const s = TestBed.inject(UiToastService);
    s.success('Збережено');
    s.success('Збережено');
    expect(s.toasts().length).toBe(1);
    s.error('Збережено');
    for (const t of ['а', 'б', 'в']) s.info(t);
    expect(s.toasts().map((t) => t.title)).toEqual(['Збережено', 'а', 'б', 'в']);
    expect(s.toasts()[0].tone).toBe('error');
  });
});
