import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { PsychologyService } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { ConsultationList } from './consultation-list';

const row = (id: string, clientName: string | null, clientCode: number) => ({
  id, clientId: `c-${id}`, clientName, clientCode, staffId: 's1', staffName: 'Психолог Тест', heldOn: '2026-12-21', format: 'office',
  visitType: 'primary', topicCodes: ['stress'], status: 'draft',
});

describe('ConsultationList', () => {
  it('без імені в рядку стоїть код клієнта, а не порожня клітинка', async () => {
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), provideFakeAuth([]), provideRouter([]), { provide: PsychologyService, useValue: {
        listPsychTopics: () => of([]), listPsychTeam: () => of([]), listPsychConsultations: () => of([row('1', null, 10), row('2', 'Вигаданий Клієнт', 11)]),
      } }],
    });
    const fixture = TestBed.createComponent(ConsultationList);
    await fixture.whenStable();
    const text = (fixture.nativeElement as HTMLElement).textContent;
    expect(text).toContain('Клієнт № 10');
    expect(text).toContain('Вигаданий Клієнт');
    expect(text).not.toContain('Клієнт № 11');
  });
});
