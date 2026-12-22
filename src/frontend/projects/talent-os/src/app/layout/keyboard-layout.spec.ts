import { layoutVariants, matches } from './keyboard-layout';

describe('keyboard-layout', () => {
  it('розпізнає запит, набраний у невірній розкладці', () => {
    expect(layoutVariants('fuhjyjv')).toContain('агроном');
    expect(matches('Агроном (Полтава)', 'fuhjyjv')).toBe(true);
  });
  it('кожне слово запиту має бути в тексті, порядок не важить', () => {
    expect(matches('Головний агроном', 'агр гол')).toBe(true);
    expect(matches('Головний агроном', 'агр бух')).toBe(false);
  });
  it('порожній запит нічого не знаходить', () => expect(matches('Агроном', '  ')).toBe(false));
});
