import { TestBed } from '@angular/core/testing';
import { OnboardingService } from 'api';
import { of } from 'rxjs';
import { provideTestI18n } from '../../../testing/test-providers';
import { PersonPicker } from './person-picker';

describe('PersonPicker', () => {
  it('шукає від двох символів, обирає людину й дозволяє змінити вибір', async () => {
    vi.useFakeTimers();
    const search = vi.fn(() => of([{ userId: 'u1', name: 'Наставник Тест', email: 'mentor@example.test' }]));
    TestBed.configureTestingModule({ providers: [provideTestI18n(), { provide: OnboardingService, useValue: { searchOnboardingPeople: search } }] });
    const fixture = TestBed.createComponent(PersonPicker);
    fixture.componentRef.setInput('label', 'Наставник');
    fixture.detectChanges();
    const el: HTMLElement = fixture.nativeElement;
    const input = el.querySelector('[data-test="person-input"]') as HTMLInputElement;

    input.value = 'н'; input.dispatchEvent(new Event('input'));
    vi.advanceTimersByTime(300);
    expect(search).not.toHaveBeenCalled();

    input.value = 'Наст'; input.dispatchEvent(new Event('input'));
    vi.advanceTimersByTime(300);
    fixture.detectChanges();
    expect(search).toHaveBeenCalledWith({ q: 'Наст' });
    (el.querySelector('[data-test="person-option"]') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(fixture.componentInstance.userId()).toBe('u1');
    expect(el.querySelector('[data-test="person-chosen"]')?.textContent).toContain('Наставник Тест');

    (el.querySelector('[data-test="person-clear"]') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(fixture.componentInstance.userId()).toBeNull();
    expect(el.querySelector('[data-test="person-input"]')).not.toBeNull();
    vi.useRealTimers();
  });
});
