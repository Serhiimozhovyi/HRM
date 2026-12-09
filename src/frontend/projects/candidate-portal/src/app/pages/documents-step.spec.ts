import { TestBed } from '@angular/core/testing';
import { PublicQuestionnaireService } from 'portal-api';
import { of } from 'rxjs';
import { provideTestI18n } from '../../testing/test-providers';
import { DocumentsStep, MAX_FILE_BYTES } from './documents-step';

describe('DocumentsStep', () => {
  const api = { uploadQuestionnaireDocument: vi.fn(), deleteQuestionnaireDocument: vi.fn() };
  function setup() {
    Object.values(api).forEach((m) => m.mockReset());
    TestBed.configureTestingModule({ providers: [provideTestI18n(), { provide: PublicQuestionnaireService, useValue: api }] });
    const f = TestBed.createComponent(DocumentsStep);
    f.componentRef.setInput('kinds', [{ code: 'tax_id', label: 'РНОКПП' }, { code: 'photo', label: 'Фото' }]);
    f.componentRef.setInput('documents', [{ fileId: 'f1', kind: 'tax_id', name: 'ipn.pdf', size: 2048, scanStatus: 'clean' }]);
    f.componentRef.setInput('requiredKinds', ['tax_id']);
    return f;
  }
  const pick = (el: HTMLElement, kind: string, file: File) => {
    const input = el.querySelector(`[data-test="upload-${kind}"]`) as HTMLInputElement;
    Object.defineProperty(input, 'files', { value: [file], configurable: true });
    input.dispatchEvent(new Event('change'));
  };

  it('завантажує файл за видом і повідомляє батьківський компонент', async () => {
    const f = setup();
    const doc = { fileId: 'f2', kind: 'photo', name: 'p.png', size: 10, scanStatus: 'clean' };
    api.uploadQuestionnaireDocument.mockReturnValue(of(doc));
    const uploaded = vi.fn();
    f.componentInstance.uploaded.subscribe(uploaded);
    await f.whenStable();
    pick(f.nativeElement, 'photo', new File(['x'], 'p.png', { type: 'image/png' }));
    await f.whenStable();
    expect(api.uploadQuestionnaireDocument.mock.calls[0][0].kind).toBe('photo');
    expect(uploaded).toHaveBeenCalledWith(doc);
  });

  it('завеликий файл не йде на сервер; видалення викликає API', async () => {
    const f = setup();
    api.deleteQuestionnaireDocument.mockReturnValue(of(undefined));
    const deleted = vi.fn();
    f.componentInstance.deleted.subscribe(deleted);
    await f.whenStable();
    const big = new File(['x'], 'big.pdf');
    Object.defineProperty(big, 'size', { value: MAX_FILE_BYTES + 1 });
    pick(f.nativeElement, 'photo', big);
    await f.whenStable();
    expect(api.uploadQuestionnaireDocument).not.toHaveBeenCalled();
    expect(f.nativeElement.textContent).toContain('завеликий');
    (f.nativeElement.querySelector('[data-test="delete-doc"]') as HTMLButtonElement).click();
    await f.whenStable();
    expect(api.deleteQuestionnaireDocument).toHaveBeenCalledWith({ fileId: 'f1' });
    expect(deleted).toHaveBeenCalledWith('f1');
  });
});
