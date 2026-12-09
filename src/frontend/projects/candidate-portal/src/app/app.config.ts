import { ApplicationConfig, isDevMode, provideAppInitializer, provideBrowserGlobalErrorListeners, inject, LOCALE_ID } from '@angular/core';
import { registerLocaleData } from '@angular/common';
import localeUk from '@angular/common/locales/uk';
import { provideHttpClient, withNoXsrfProtection } from '@angular/common/http';
import { provideRouter, withComponentInputBinding } from '@angular/router';
import { provideTransloco, TranslocoService } from '@jsverse/transloco';
import { provideApiConfiguration } from 'portal-api';
import { firstValueFrom } from 'rxjs';
import { routes } from './app.routes';
import { TranslocoHttpLoader } from './core/transloco-loader';

registerLocaleData(localeUk);

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideRouter(routes, withComponentInputBinding()),
    // Сесія анкети — cookie HttpOnly/SameSite=Strict на /public (той самий origin); XSRF-токена немає, обробка помилок — у компонентах.
    provideHttpClient(withNoXsrfProtection()),
    provideApiConfiguration(''),
    { provide: LOCALE_ID, useValue: 'uk' },
    provideTransloco({
      config: { availableLangs: ['uk'], defaultLang: 'uk', reRenderOnLangChange: false, prodMode: !isDevMode() },
      loader: TranslocoHttpLoader,
    }),
    provideAppInitializer(() => firstValueFrom(inject(TranslocoService).load('uk'))),
  ],
};
