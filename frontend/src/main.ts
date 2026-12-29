// Registers the shared lk-* PWA elements (update prompt, offline banner, install hint) before bootstrap so
// lk-install-hint captures the browser's one-shot `beforeinstallprompt` event.
import '@lifekit-hq/elements';

import {bootstrapApplication} from '@angular/platform-browser';
import {provideErrorReporter} from '@lifekit-hq/core/monitoring';

import {AppComponent} from './app/app.component';
import {appConfig} from './app/app.config';
import {installCrashFallback, showCrashScreen} from './app/core/diagnostics/crash-screen';
import {loadReporterConfig} from './app/core/diagnostics/error-reporter';

installCrashFallback(window);
// The reporter's providers come first so the app's own CrashErrorHandler, which forwards to it, is the one that stays.
loadReporterConfig()
  .then(reporter =>
    bootstrapApplication(AppComponent, {
      ...appConfig,
      providers: [provideErrorReporter(reporter), ...appConfig.providers],
    })
  )
  .catch((error: unknown) => {
    console.error(error);
    showCrashScreen(document, error);
  });
