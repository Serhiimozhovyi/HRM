import { TestBed } from '@angular/core/testing';
import { OnboardingService } from 'api';
import { of } from 'rxjs';
import { task } from '../../../../testing/onboarding-fixtures';
import { provideTestI18n } from '../../../../testing/test-providers';
import { DocumentDialog } from './document-dialog';

describe('DocumentDialog', () => {
  it('вимагає файл або паперовий оригінал і надсилає вибране', async () => {
    const paper = vi.fn(() => of(task({ paperOriginal: true })));
    const upload = vi.fn(() => of(task({ fileId: 'f1' })));
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), { provide: OnboardingService, useValue: { markOnboardingPaperOriginal: paper, uploadOnboardingTaskFile: upload } }],
    });
    const fixture = TestBed.createComponent(DocumentDialog);
    fixture.componentRef.setInput('taskId', 't1');
    fixture.componentRef.setInput('title', 'Посадова інструкція');
    const done = vi.fn();
    fixture.componentInstance.done.subscribe(done);
    await fixture.whenStable();
    const el: HTMLElement = fixture.nativeElement;
    const save = () => (el.querySelector('[data-test="document-save"]') as HTMLButtonElement).click();
    save();
    await fixture.whenStable();
    expect(el.textContent).toContain('Додайте файл або позначте паперовий оригінал');
    expect(paper).not.toHaveBeenCalled();
    (el.querySelector('[data-test="document-paper"]') as HTMLInputElement).click();
    await fixture.whenStable();
    save();
    expect(paper).toHaveBeenCalledWith({ id: 't1' });
    expect(upload).not.toHaveBeenCalled();
    expect(done).toHaveBeenCalled();
  });
});
