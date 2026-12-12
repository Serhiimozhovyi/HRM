import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { routes } from '../../app.routes';
import { inboxItem } from '../../../testing/manager-fixtures';
import { provideTestI18n } from '../../../testing/test-providers';
import { InboxItems } from '../manager/manager-tables';

describe('Вхідні: строки, помилки даних і військовий облік', () => {
  it('нові види показують заголовок із сервера, власну назву модуля й посилання на задачу', async () => {
    TestBed.configureTestingModule({ providers: [provideRouter(routes), provideTestI18n()] });
    const fixture = TestBed.createComponent(InboxItems);
    const items = [
      inboxItem({ key: 'a', kind: 'hr-deadlines.task', module: 'HrAdmin', title: 'Закінчується строковий договір · 30 дн', link: '/hr-control/tasks/t1' }),
      inboxItem({ key: 'b', kind: 'hr-data.issue', module: 'HrAdmin', title: 'Дані 1С: Немає дати прийому', link: '/hr-control/tasks/t2' }),
      inboxItem({ key: 'c', kind: 'hr-military.task', module: 'HrAdmin', title: 'Військовий облік: Строк бронювання', link: '/military/tasks/t3' }),
    ];
    fixture.componentRef.setInput('items', items);
    await fixture.whenStable();
    const rows = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('[data-test="inbox-item"]'));
    expect(rows.length).toBe(3);
    expect(rows[0].textContent).toContain('Закінчується строковий договір · 30 дн');
    expect(rows[0].textContent).toContain('Строки і контроль даних');
    expect(rows[1].textContent).toContain('Дані 1С: Немає дати прийому');
    expect(rows[2].textContent).toContain('Військовий облік: Строк бронювання');
    expect(rows[2].textContent).toContain('Військовий облік');
    expect(rows[2].textContent).not.toContain('Запити до HR');
    expect(rows.map((r) => r.querySelector('[data-test="inbox-open"]')?.getAttribute('href'))).toEqual(['/hr-control/tasks/t1', '/hr-control/tasks/t2', '/military/tasks/t3']);
  });
});
