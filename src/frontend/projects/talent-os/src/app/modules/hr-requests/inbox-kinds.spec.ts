import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { routes } from '../../app.routes';
import { inboxItem } from '../../../testing/manager-fixtures';
import { provideTestI18n } from '../../../testing/test-providers';
import { InboxItems } from '../manager/manager-tables';

describe('Вхідні: дії запитів до HR', () => {
  it('нові види мають людські назви й посилання на запит', async () => {
    TestBed.configureTestingModule({ providers: [provideRouter(routes), provideTestI18n()] });
    const fixture = TestBed.createComponent(InboxItems);
    const kinds: [string, string, string][] = [
      ['processes.approval', 'Processes', 'Погодження запиту до HR'], ['processes.attention', 'Processes', 'Процес: потрібна увага'],
      ['hr-requests.fulfil', 'HrAdmin', 'Виконати погоджений запит'], ['hr-requests.reply', 'HrAdmin', 'Відповідь ініціатора на питання HR'],
      ['hr-requests.clarification', 'HrAdmin', 'Уточнення від HR'], ['hr-requests.unrouted', 'HrAdmin', 'Запит без кадровика'],
    ];
    fixture.componentRef.setInput('items', kinds.map(([kind, module], i) => inboxItem({ key: `k${i}`, kind, module, link: '/hr-requests/r1' })));
    await fixture.whenStable();
    const rows = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('[data-test="inbox-item"]'));
    expect(rows.length).toBe(6);
    kinds.forEach(([, , label], i) => expect(rows[i].textContent).toContain(label));
    expect(rows[2].textContent).toContain('Запити до HR');
    expect(rows[0].querySelector('[data-test="inbox-open"]')?.getAttribute('href')).toBe('/hr-requests/r1');
  });
});
