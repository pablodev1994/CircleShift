import { DestroyRef, Injectable, inject } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router } from '@angular/router';
import { filter } from 'rxjs';

import { focusElement, focusWhenPresent } from './focus';

/**
 * After an in-app navigation the link or button that started it is usually
 * gone, which drops keyboard focus to <body> and tells screen readers nothing.
 * This moves focus to the new page's heading (or to the URL fragment's target),
 * the way a full page load would start at the top.
 *
 * Query-string-only changes (directory search, paging) keep focus where it is;
 * those components manage focus themselves.
 */
@Injectable({ providedIn: 'root' })
export class RouteFocusService {
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  private previousPath: string | null = null;
  private started = false;

  start(): void {
    if (this.started) {
      return;
    }
    this.started = true;
    this.router.events
      .pipe(
        filter((event): event is NavigationEnd => event instanceof NavigationEnd),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe((event) => this.onNavigated(event.urlAfterRedirects));
  }

  /** Moves focus to the current page's main heading, or to <main>. */
  async focusPage(): Promise<void> {
    if (!(await focusWhenPresent('main h1'))) {
      const main = document.getElementById('main');
      if (main) {
        focusElement(main);
      }
    }
  }

  private onNavigated(url: string): void {
    const tree = this.router.parseUrl(url);
    const path = url.split(/[?#]/)[0] ?? '/';
    const isFirst = this.previousPath === null;
    const pathChanged = path !== this.previousPath;
    this.previousPath = path;

    if (tree.fragment) {
      void focusWhenPresent(`#${CSS.escape(tree.fragment)}`);
    } else if (pathChanged && !isFirst) {
      // The first load already starts at the top of the document.
      void this.focusPage();
    }
  }
}
