import { AfterViewInit, Component, ElementRef, EventEmitter, Input, NgZone, OnDestroy, Output, ViewChild } from '@angular/core';
import {
  ANALYSIS_WIDTH,
  QUALITY_LIMITS,
  QUALITY_MESSAGES,
  QualityIssue,
  edgeStrengths,
  issuesOf,
  measure,
  measureCanvas,
  motionBetween,
  toGray,
} from './document-quality';

/** Intervalo da análise ao vivo e quantos quadros bons seguidos disparam a captura automática (~1 s). */
const ANALYSIS_INTERVAL_MS = 180;
const GOOD_FRAMES_TO_CAPTURE = 5;
/** Depois deste tempo o botão de captura manual aparece (a foto manual também passa pela verificação). */
const MANUAL_AFTER_MS = 6000;
/** Margem em volta da moldura usada para achar as bordas do documento (fração da largura da moldura). */
const FRAME_MARGIN = 0.08;
/** Largura máxima da foto enviada (px); a foto nunca é ampliada. */
const OUTPUT_MAX_WIDTH = 1600;
const OUTPUT_JPEG_QUALITY = 0.92;

interface Rect {
  x: number;
  y: number;
  width: number;
  height: number;
}

/**
 * 1.4.0 - Câmera traseira ao vivo com moldura fixa no formato do cartão (CNH/RG). Mede foco, luz, reflexo, enquadramento
 * e estabilidade a cada quadro, orienta o usuário e fotografa sozinha quando tudo fica bom por ~1 s. A foto sai recortada
 * na moldura. Sem câmera (permissão negada, navegador embutido), emite `unavailable` para a tela usar o seletor de foto.
 */
@Component({
  selector: 'app-document-camera',
  templateUrl: './document-camera.component.html',
  styleUrls: ['./document-camera.component.scss'],
})
export class DocumentCameraComponent implements AfterViewInit, OnDestroy {
  @Input() title = '';
  @Output() captured = new EventEmitter<string>();
  @Output() cancelled = new EventEmitter<void>();
  @Output() unavailable = new EventEmitter<string>();

  @ViewChild('video') private videoRef?: ElementRef<HTMLVideoElement>;
  @ViewChild('frame') private frameRef?: ElementRef<HTMLDivElement>;

  hint = 'Abrindo a câmera…';
  ready = false;
  good = false;
  progress = 0;
  manualAvailable = false;
  capturing = false;

  private stream: MediaStream | null = null;
  private analysisTimer?: ReturnType<typeof setInterval>;
  private manualTimer?: ReturnType<typeof setTimeout>;
  private previous: Float32Array | null = null;
  private goodFrames = 0;
  private readonly analysisCanvas = document.createElement('canvas');
  private destroyed = false;

  constructor(private zone: NgZone) {}

  async ngAfterViewInit(): Promise<void> {
    if (!navigator.mediaDevices?.getUserMedia) {
      this.unavailable.emit('Seu navegador não permite usar a câmera aqui.');
      return;
    }

    try {
      this.stream = await navigator.mediaDevices.getUserMedia({
        audio: false,
        // Resolução alta: a foto sai do recorte da moldura (cerca de 2/3 da largura do quadro)
        video: { facingMode: { ideal: 'environment' }, width: { ideal: 3840 }, height: { ideal: 2160 } },
      });
    } catch (error) {
      const name = (error as DOMException)?.name;
      this.unavailable.emit(name === 'NotAllowedError' || name === 'SecurityError'
        ? 'Sem permissão para usar a câmera.'
        : 'Não foi possível abrir a câmera.');
      return;
    }

    if (this.destroyed) {
      this.stopStream();
      return;
    }

    const video = this.videoRef!.nativeElement;
    video.srcObject = this.stream;
    try {
      await video.play();
    } catch {
      // iOS pode exigir gesto; o vídeo é mudo e inline, normalmente toca sozinho
    }

    this.ready = true;
    this.hint = QUALITY_MESSAGES.NOT_FRAMED;
    this.zone.runOutsideAngular(() => {
      this.analysisTimer = setInterval(() => this.analyze(), ANALYSIS_INTERVAL_MS);
    });
    this.manualTimer = setTimeout(() => (this.manualAvailable = true), MANUAL_AFTER_MS);
  }

  ngOnDestroy(): void {
    this.destroyed = true;
    this.stop();
  }

  cancel(): void {
    this.stop();
    this.cancelled.emit();
  }

  /** Captura (automática ou manual): recorta a moldura no quadro em resolução cheia e confere a qualidade. */
  capture(): void {
    const video = this.videoRef?.nativeElement;
    const rect = this.frameRect(0);
    if (!video || !rect || this.capturing) {
      return;
    }

    this.capturing = true;
    const width = Math.round(Math.min(OUTPUT_MAX_WIDTH, rect.width));
    const height = Math.round(rect.height * (width / rect.width));
    const canvas = document.createElement('canvas');
    canvas.width = width;
    canvas.height = height;
    const context = canvas.getContext('2d')!;
    context.imageSmoothingEnabled = true;
    context.imageSmoothingQuality = 'high';
    context.drawImage(video, rect.x, rect.y, rect.width, rect.height, 0, 0, width, height);

    const issues = issuesOf(measureCanvas(canvas, width, height));
    if (issues.length) {
      this.zone.run(() => {
        this.capturing = false;
        this.goodFrames = 0;
        this.progress = 0;
        this.hint = QUALITY_MESSAGES[issues[0]];
      });
      return;
    }

    const image = canvas.toDataURL('image/jpeg', OUTPUT_JPEG_QUALITY);
    this.stop();
    this.zone.run(() => this.captured.emit(image));
  }

  /** Análise de um quadro: moldura + margem reduzida a ANALYSIS_WIDTH px. */
  private analyze(): void {
    const video = this.videoRef?.nativeElement;
    const outer = this.frameRect(FRAME_MARGIN);
    if (!video || !outer || this.capturing || video.readyState < 2) {
      return;
    }

    const width = ANALYSIS_WIDTH;
    const height = Math.max(1, Math.round(outer.height * (width / outer.width)));
    const canvas = this.analysisCanvas;
    canvas.width = width;
    canvas.height = height;
    const context = canvas.getContext('2d', { willReadFrequently: true })!;
    context.imageSmoothingEnabled = true;
    context.imageSmoothingQuality = 'high';
    context.drawImage(video, outer.x, outer.y, outer.width, outer.height, 0, 0, width, height);
    const gray = toGray(context.getImageData(0, 0, width, height));

    const margin = Math.round(width * FRAME_MARGIN / (1 + 2 * FRAME_MARGIN));
    const metrics = measure(gray, width, height, margin, margin, width - margin, height - margin);
    const framed = edgeStrengths(gray, width, height, margin).every(edge => edge >= QUALITY_LIMITS.minEdge);
    const moving = motionBetween(this.previous, gray) > QUALITY_LIMITS.maxMotion;
    this.previous = gray;

    const quality = issuesOf(metrics);
    const light = quality.filter(issue => issue === 'DARK' || issue === 'OVEREXPOSED');
    const issues: QualityIssue[] = [
      ...light,
      ...(framed ? [] : ['NOT_FRAMED' as QualityIssue]),
      ...quality.filter(issue => !light.includes(issue)),
      ...(moving ? ['MOVING' as QualityIssue] : []),
    ];

    const good = issues.length === 0;
    this.goodFrames = good ? this.goodFrames + 1 : 0;
    const hint = good ? 'Perfeito, segure assim…' : QUALITY_MESSAGES[issues[0]];

    this.zone.run(() => {
      this.good = good;
      this.progress = Math.min(1, this.goodFrames / GOOD_FRAMES_TO_CAPTURE);
      this.hint = hint;
    });

    if (this.goodFrames >= GOOD_FRAMES_TO_CAPTURE) {
      this.capture();
    }
  }

  /**
   * Área da moldura em pixels do vídeo (o vídeo é exibido com object-fit: cover), ampliada por `margin`
   * (fração da largura da moldura) de cada lado e limitada ao quadro.
   */
  private frameRect(margin: number): Rect | null {
    const video = this.videoRef?.nativeElement;
    const frame = this.frameRef?.nativeElement;
    if (!video || !frame || !video.videoWidth || !video.videoHeight) {
      return null;
    }

    const box = video.getBoundingClientRect();
    const target = frame.getBoundingClientRect();
    const scale = Math.max(box.width / video.videoWidth, box.height / video.videoHeight);
    const offsetX = (box.width - video.videoWidth * scale) / 2;
    const offsetY = (box.height - video.videoHeight * scale) / 2;
    const extra = target.width * margin;

    const x = Math.max(0, (target.left - extra - box.left - offsetX) / scale);
    const y = Math.max(0, (target.top - extra - box.top - offsetY) / scale);
    const right = Math.min(video.videoWidth, (target.right + extra - box.left - offsetX) / scale);
    const bottom = Math.min(video.videoHeight, (target.bottom + extra - box.top - offsetY) / scale);
    return right > x && bottom > y ? { x, y, width: right - x, height: bottom - y } : null;
  }

  private stop(): void {
    if (this.analysisTimer) {
      clearInterval(this.analysisTimer);
      this.analysisTimer = undefined;
    }

    if (this.manualTimer) {
      clearTimeout(this.manualTimer);
      this.manualTimer = undefined;
    }

    this.stopStream();
  }

  private stopStream(): void {
    this.stream?.getTracks().forEach(track => track.stop());
    this.stream = null;
    const video = this.videoRef?.nativeElement;
    if (video) {
      video.srcObject = null;
    }
  }
}
