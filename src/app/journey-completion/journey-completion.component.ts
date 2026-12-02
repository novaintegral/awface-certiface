import { Component, OnDestroy, OnInit } from '@angular/core';
import { Router } from '@angular/router';
import { Subscription, catchError, exhaustMap, of, timer } from 'rxjs';
import { AwfaceService } from '../awface/awface.service';
import { AwfaceCompletionResult, AwfaceJourneySession } from '../awface/models';

@Component({
  selector: 'app-journey-completion',
  templateUrl: './journey-completion.component.html',
  styleUrls: ['./journey-completion.component.scss'],
})
export class JourneyCompletionComponent implements OnInit, OnDestroy {
  private readonly closeDelayMs = 6000;
  private progressTimer?: ReturnType<typeof setInterval>;
  private closeTimer?: ReturnType<typeof setTimeout>;
  private completionPolling?: Subscription;
  private closeCountdownStarted = false;

  session: AwfaceJourneySession | null = null;
  result: AwfaceCompletionResult | null = null;
  closeProgress = 0;
  closeBlocked = false;

  constructor(public awfaceService: AwfaceService, private router: Router) {}

  ngOnInit(): void {
    this.session = this.awfaceService.getActiveSession();
    this.result = this.awfaceService.getCompletionResult() || {
      status: 'PENDING',
      message: 'A prova de vida foi enviada e está em processo de validação.',
    };

    if (this.success) {
      this.startCloseCountdown();
      return;
    }

    if (this.pending) {
      this.startCompletionPolling();
    }
  }

  ngOnDestroy(): void {
    if (this.progressTimer) {
      clearInterval(this.progressTimer);
    }

    if (this.closeTimer) {
      clearTimeout(this.closeTimer);
    }

    this.completionPolling?.unsubscribe();
  }

  /** DEFERRED é exibido como sucesso: a prova de vida terminou e a entrega ao Host segue em retentativa. */
  get success(): boolean {
    return this.result?.status === 'SUCCESS' || this.result?.status === 'DEFERRED';
  }

  get pending(): boolean {
    return this.result?.status === 'PENDING';
  }

  get failed(): boolean {
    return this.result?.status === 'FAILED';
  }

  getTenantLogo(): string {
    return this.awfaceService.getJourneyLogoSource(this.session);
  }

  private startCloseCountdown(): void {
    if (this.closeCountdownStarted) {
      return;
    }

    this.closeCountdownStarted = true;
    const startedAt = Date.now();

    this.progressTimer = setInterval(() => {
      const elapsed = Date.now() - startedAt;
      this.closeProgress = Math.min(100, Math.round((elapsed / this.closeDelayMs) * 100));
    }, 100);

    this.closeTimer = setTimeout(() => {
      if (this.progressTimer) {
        clearInterval(this.progressTimer);
      }

      this.closeProgress = 100;
      window.close();

      setTimeout(() => {
        this.closeBlocked = true;
      }, 300);
    }, this.closeDelayMs);
  }

  private startCompletionPolling(): void {
    const journeyId = this.session?.id || this.awfaceService.getActiveJourneyId();
    if (!journeyId) {
      this.result = {
        status: 'FAILED',
        message: 'A jornada não foi encontrada para consultar a comunicação final.',
      };
      this.awfaceService.saveCompletionResult(this.result);
      return;
    }

    this.completionPolling?.unsubscribe();
    this.completionPolling = timer(0, 5000).pipe(
      exhaustMap(() => this.awfaceService.getCompletionStatus(journeyId).pipe(
        catchError(() => of<AwfaceCompletionResult | null>(null))
      ))
    ).subscribe(result => {
      if (!result) {
        return;
      }

      if (result.status === 'AWAITING_DOCUMENT') {
        // 1.2.0: prova de vida aprovada na jornada com documento; segue para a foto do RG/CNH.
        this.completionPolling?.unsubscribe();
        if (result.documentDeadlineAt) {
          this.awfaceService.saveDocumentDeadline(result.documentDeadlineAt);
        }
        this.router.navigateByUrl('/journey-document');
        return;
      }

      this.result = result;
      this.awfaceService.saveCompletionResult(result);

      if (result.status === 'PENDING') {
        return;
      }

      this.completionPolling?.unsubscribe();
      if (this.success) {
        this.startCloseCountdown();
      }
    });
  }
}
