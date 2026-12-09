import { buildFields } from './requisition-create';

const base = {
  comment: '', description: ' Продаж зернових ', responsibilities: 'Пошук клієнтів\n\n  Ведення договорів ', requirements: 'Досвід від 2 років',
  conditions: ' Офіс у Києві ', vacancyType: 'permanent' as const, expectedReturnDate: '2027-01-01', reservationNeeded: false,
};

describe('buildFields (БВ-1)', () => {
  it('текст і списки: описи обрізаються, обов\'язки й вимоги стають масивами рядків', () => {
    expect(buildFields(base)).toEqual({
      description: 'Продаж зернових', responsibilities: ['Пошук клієнтів', 'Ведення договорів'], requirements: ['Досвід від 2 років'],
      conditions: 'Офіс у Києві', vacancyType: 'permanent', reservationNeeded: false,
    });
  });

  it('для постійної вакансії дата повернення не надсилається, для інших типів — надсилається', () => {
    expect(buildFields(base)).not.toHaveProperty('expectedReturnDate');
    const maternity = buildFields({ ...base, vacancyType: 'maternity', reservationNeeded: true, comment: 'Терміново' });
    expect(maternity).toMatchObject({ vacancyType: 'maternity', expectedReturnDate: '2027-01-01', reservationNeeded: true, comment: 'Терміново' });
  });
});
