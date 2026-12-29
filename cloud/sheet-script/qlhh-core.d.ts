/** Kiểu cho phần dùng chung với cloud/worker (saleworkmap.ts). Mã thật nằm ở qlhh-core.js. */
declare const QLHH: {
  removeTones(s: string | null | undefined): string;
  key(s: string): string;
  cleanTrackingCode(raw: string): string;
  normalizeScientificOrderId(v: string): string;
  parseQuantity(v: string): number;
  parseMoney(v: string): number;
  extractDate(v: string, year: number): string;
  detectCarrierByTrackingCode(v: string): string | null;
  sheetToParcels(tabs: Record<string, string>[][], opts: { skipTypes?: string; maxDays?: string; onlyReturns?: boolean; now: number; year: number }): { parcels: unknown[] };
  parseProductAndVariation(prod: string, variation: string, sku: string): { product: string; color: string; size: string; extraNote: string };
};
export default QLHH;
