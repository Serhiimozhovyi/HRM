import { Directive, TemplateRef, ViewContainerRef, effect, inject, input } from '@angular/core';
import { AuthService } from './auth.service';

/** `<button *hasPermission="'recruiting.requisition.approve'">` — рендерить, лише якщо дозвіл є. */
@Directive({ selector: '[hasPermission]' })
export class HasPermissionDirective {
  readonly permission = input.required<string>({ alias: 'hasPermission' });

  private readonly auth = inject(AuthService);
  private readonly template = inject(TemplateRef);
  private readonly container = inject(ViewContainerRef);
  private shown = false;

  constructor() {
    effect(() => {
      const allowed = this.auth.user() !== null && this.auth.hasPermission(this.permission());
      if (allowed && !this.shown) {
        this.container.createEmbeddedView(this.template);
        this.shown = true;
      } else if (!allowed && this.shown) {
        this.container.clear();
        this.shown = false;
      }
    });
  }
}
