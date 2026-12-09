import { Injectable, signal } from '@angular/core';
import { provideTransloco, TranslocoLoader, Translation } from '@jsverse/transloco';
import { of } from 'rxjs';
import uk from '../../public/i18n/uk.json';
import { BffUser } from 'api';
import { AuthService } from '../app/core/auth/auth.service';

@Injectable()
class InlineLoader implements TranslocoLoader {
  getTranslation() {
    return of(uk as Translation);
  }
}

export function provideTestI18n() {
  return provideTransloco({
    config: { availableLangs: ['uk'], defaultLang: 'uk', reRenderOnLangChange: false, prodMode: true },
    loader: InlineLoader,
  });
}

/** Підміна AuthService з заданими дозволами. */
export function provideFakeAuth(permissions: string[], name = 'Тест') {
  const user = signal<BffUser | null>({ name, permissions, scopes: [] });
  return {
    provide: AuthService,
    useValue: {
      user: user.asReadonly(),
      isAuthenticated: () => true,
      ensureLoaded: () => Promise.resolve(user()),
      hasPermission: (c: string) => (user()?.permissions ?? []).includes(c),
      redirectToLogin: () => undefined,
    },
  };
}
