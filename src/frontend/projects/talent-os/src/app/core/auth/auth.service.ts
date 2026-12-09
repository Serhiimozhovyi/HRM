import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { DOCUMENT } from '@angular/common';
import { BffUser } from 'api';
import { firstValueFrom } from 'rxjs';

@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly http = inject(HttpClient);
  private readonly document = inject(DOCUMENT);

  private readonly _user = signal<BffUser | null>(null);
  private pending: Promise<BffUser | null> | null = null;

  readonly user = this._user.asReadonly();
  readonly isAuthenticated = computed(() => this._user() !== null);
  private readonly permissionSet = computed(() => new Set(this._user()?.permissions ?? []));

  /** Читає /bff/user один раз; 401 означає «не автентифіковано». */
  ensureLoaded(): Promise<BffUser | null> {
    this.pending ??= this.fetchUser();
    return this.pending;
  }

  hasPermission(code: string): boolean {
    return this.permissionSet().has(code);
  }

  redirectToLogin(returnUrl: string): void {
    this.document.location.assign(`/bff/login?returnUrl=${encodeURIComponent(returnUrl)}`);
  }

  private async fetchUser(): Promise<BffUser | null> {
    try {
      const user = await firstValueFrom(this.http.get<BffUser>('/bff/user'));
      this._user.set(user);
      return user;
    } catch (e) {
      this.pending = null;
      if (e instanceof HttpErrorResponse && (e.status === 401 || e.status === 403)) {
        this._user.set(null);
        return null;
      }
      throw e;
    }
  }
}

