/**
 * 1.4.0 - Qualidade da foto do documento, medida no celular (a mesma conta é refeita no servidor, com limites um pouco
 * mais tolerantes). Todas as medidas são feitas em tons de cinza, com a imagem reduzida a ANALYSIS_WIDTH px de largura.
 * A foto final é reduzida pela média de área, como no servidor, para os números baterem; a análise ao vivo usa a
 * redução do navegador (só orienta o usuário).
 */

/** Largura da imagem analisada (px). O servidor usa a mesma. */
export const ANALYSIS_WIDTH = 320;

/** Limites da tela. Ajuste aqui (o servidor tem os seus em AwfaceOptions:DocumentQuality). */
export const QUALITY_LIMITS = {
  /** Nitidez mínima: menor variância das segundas derivadas (x e y). Pega foco ruim e tremido. */
  minSharpness: 90,
  /** Luminância média aceita (0 a 255). */
  minBrightness: 70,
  maxBrightness: 205,
  /** Desvio padrão mínimo da luminância (contraste). */
  minContrast: 25,
  /** Proporção máxima de pixels estourados (>= 250): reflexo. */
  maxGlare: 0.015,
  /** Força mínima de borda junto à moldura para considerar o documento encaixado. */
  minEdge: 12,
  /** Diferença média máxima entre quadros seguidos (câmera parada). */
  maxMotion: 8,
};

export type QualityIssue = 'DARK' | 'OVEREXPOSED' | 'LOW_CONTRAST' | 'GLARE' | 'BLURRY' | 'NOT_FRAMED' | 'MOVING';

export interface QualityMetrics {
  brightness: number;
  contrast: number;
  glare: number;
  sharpness: number;
}

export const QUALITY_MESSAGES: Record<QualityIssue, string> = {
  DARK: 'Pouca luz. Vá para um local mais claro.',
  OVEREXPOSED: 'Luz forte demais. Saia da luz direta.',
  LOW_CONTRAST: 'Use uma superfície escura e lisa.',
  GLARE: 'Reflexo no documento. Incline um pouco o celular.',
  BLURRY: 'Sem foco. Segure firme até ficar nítido.',
  NOT_FRAMED: 'Encaixe o documento inteiro na moldura.',
  MOVING: 'Segure firme o celular.',
};

/** Tons de cinza (luminância BT.601) de um ImageData. */
export function toGray(data: ImageData): Float32Array {
  const pixels = data.data;
  const gray = new Float32Array(data.width * data.height);
  for (let i = 0, p = 0; i < gray.length; i++, p += 4) {
    gray[i] = 0.299 * pixels[p] + 0.587 * pixels[p + 1] + 0.114 * pixels[p + 2];
  }

  return gray;
}

/**
 * Luz, contraste, reflexo e nitidez da área [x0, x1) × [y0, y1) da imagem em cinza.
 * Nitidez: menor entre as variâncias das segundas derivadas em x e em y (o tremido apaga uma direção só).
 */
export function measure(gray: Float32Array, width: number, height: number, x0 = 0, y0 = 0, x1 = width, y1 = height): QualityMetrics {
  let sum = 0;
  let sumSq = 0;
  let glare = 0;
  let count = 0;
  for (let y = y0; y < y1; y++) {
    for (let x = x0; x < x1; x++) {
      const value = gray[y * width + x];
      sum += value;
      sumSq += value * value;
      if (value >= 250) {
        glare++;
      }
      count++;
    }
  }

  let sx = 0, sxSq = 0, sy = 0, sySq = 0, n = 0;
  for (let y = Math.max(1, y0); y < Math.min(height - 1, y1); y++) {
    for (let x = Math.max(1, x0); x < Math.min(width - 1, x1); x++) {
      const i = y * width + x;
      const center = 2 * gray[i];
      const dxx = gray[i - 1] + gray[i + 1] - center;
      const dyy = gray[i - width] + gray[i + width] - center;
      sx += dxx;
      sxSq += dxx * dxx;
      sy += dyy;
      sySq += dyy * dyy;
      n++;
    }
  }

  const mean = count ? sum / count : 0;
  const variance = (total: number, totalSq: number) => (n ? totalSq / n - (total / n) ** 2 : 0);
  return {
    brightness: mean,
    contrast: Math.sqrt(Math.max(0, (count ? sumSq / count : 0) - mean * mean)),
    glare: count ? glare / count : 0,
    sharpness: Math.min(variance(sx, sxSq), variance(sy, sySq)),
  };
}

/** Problemas de qualidade, do mais importante para o menos (a tela mostra o primeiro). */
export function issuesOf(metrics: QualityMetrics): QualityIssue[] {
  const issues: QualityIssue[] = [];
  if (metrics.brightness < QUALITY_LIMITS.minBrightness) {
    issues.push('DARK');
  } else if (metrics.brightness > QUALITY_LIMITS.maxBrightness) {
    issues.push('OVEREXPOSED');
  }

  if (metrics.glare > QUALITY_LIMITS.maxGlare) {
    issues.push('GLARE');
  }

  if (metrics.contrast < QUALITY_LIMITS.minContrast) {
    issues.push('LOW_CONTRAST');
  }

  if (metrics.sharpness < QUALITY_LIMITS.minSharpness) {
    issues.push('BLURRY');
  }

  return issues;
}

/**
 * Força das quatro bordas do documento junto à moldura. A imagem analisada é a moldura com uma margem de
 * `margin` px em volta; para cada lado, procura a linha (ou coluna) de maior variação de luz numa
 * faixa em torno da borda esperada, só no trecho central (70%) do lado.
 */
export function edgeStrengths(gray: Float32Array, width: number, height: number, margin: number): number[] {
  const band = Math.max(3, Math.round(margin * 1.2));
  const horizontal = (row: number) => {
    let total = 0;
    const from = Math.round(width * 0.15), to = Math.round(width * 0.85);
    for (let x = from; x < to; x++) {
      total += Math.abs(gray[(row + 1) * width + x] - gray[(row - 1) * width + x]);
    }
    return total / (to - from);
  };
  const vertical = (column: number) => {
    let total = 0;
    const from = Math.round(height * 0.15), to = Math.round(height * 0.85);
    for (let y = from; y < to; y++) {
      total += Math.abs(gray[y * width + column + 1] - gray[y * width + column - 1]);
    }
    return total / (to - from);
  };
  const strongest = (center: number, limit: number, probe: (position: number) => number) => {
    let best = 0;
    for (let position = Math.max(1, center - band); position <= Math.min(limit - 2, center + band); position++) {
      best = Math.max(best, probe(position));
    }
    return best;
  };

  return [
    strongest(margin, height, horizontal),
    strongest(height - 1 - margin, height, horizontal),
    strongest(margin, width, vertical),
    strongest(width - 1 - margin, width, vertical),
  ];
}

/** Diferença média entre dois quadros do mesmo tamanho (0 a 255). */
export function motionBetween(previous: Float32Array | null, current: Float32Array): number {
  if (!previous || previous.length !== current.length) {
    return 255;
  }

  let total = 0;
  for (let i = 0; i < current.length; i += 3) {
    total += Math.abs(current[i] - previous[i]);
  }

  return total / Math.ceil(current.length / 3);
}

/** Redução pela média de área (igual ao servidor: DocumentQualityAnalyzer.AreaDownscale). */
export function areaDownscale(source: Float32Array, sourceWidth: number, sourceHeight: number, targetWidth: number) {
  const width = Math.min(targetWidth, sourceWidth);
  const height = Math.max(1, Math.round(sourceHeight * (width / sourceWidth)));
  const gray = new Float32Array(width * height);
  const factorX = sourceWidth / width;
  const factorY = sourceHeight / height;
  for (let y = 0; y < height; y++) {
    const y0 = Math.floor(y * factorY);
    const y1 = Math.max(y0 + 1, Math.min(sourceHeight, Math.floor((y + 1) * factorY)));
    for (let x = 0; x < width; x++) {
      const x0 = Math.floor(x * factorX);
      const x1 = Math.max(x0 + 1, Math.min(sourceWidth, Math.floor((x + 1) * factorX)));
      let total = 0;
      for (let sy = y0; sy < y1; sy++) {
        const row = sy * sourceWidth;
        for (let sx = x0; sx < x1; sx++) {
          total += source[row + sx];
        }
      }
      gray[y * width + x] = total / ((y1 - y0) * (x1 - x0));
    }
  }

  return { gray, width, height };
}

/** Mede uma imagem já recortada (foto final): cinza em resolução cheia, média de área até ANALYSIS_WIDTH e medidas. */
export function measureCanvas(source: HTMLCanvasElement | HTMLImageElement, sourceWidth: number, sourceHeight: number): QualityMetrics {
  let canvas: HTMLCanvasElement;
  if (source instanceof HTMLCanvasElement) {
    canvas = source;
  } else {
    canvas = document.createElement('canvas');
    canvas.width = sourceWidth;
    canvas.height = sourceHeight;
    canvas.getContext('2d')!.drawImage(source, 0, 0, sourceWidth, sourceHeight);
  }

  const full = toGray(canvas.getContext('2d', { willReadFrequently: true })!.getImageData(0, 0, sourceWidth, sourceHeight));
  const small = areaDownscale(full, sourceWidth, sourceHeight, ANALYSIS_WIDTH);
  return measure(small.gray, small.width, small.height);
}
