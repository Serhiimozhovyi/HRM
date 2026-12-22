const EN = "qwertyuiop[]asdfghjkl;'zxcvbnm,.`";
const UK = "йцукенгшщзхїфівапролджєячсмитьбю'";

const TO_UK = new Map([...EN].map((c, i) => [c, UK[i]]));
const TO_EN = new Map([...UK].map((c, i) => [c, EN[i]]));

const map = (s: string, m: ReadonlyMap<string, string>): string => [...s].map((c) => m.get(c) ?? c).join('');

/** Запит і той самий запит, набраний у невірній розкладці («dfrfycsz» → «вакансія»). */
export function layoutVariants(query: string): string[] {
  const q = query.trim().toLowerCase();
  if (!q) return [];
  return [...new Set([q, map(q, TO_UK), map(q, TO_EN)])];
}

/** Кожне слово запиту (в будь-якій розкладці) є в тексті. */
export function matches(text: string, query: string): boolean {
  const t = text.toLowerCase();
  return layoutVariants(query).some((v) => v.split(/\s+/).every((w) => t.includes(w)));
}
