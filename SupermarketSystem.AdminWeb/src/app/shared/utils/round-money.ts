/** تقريب ناتج حسبة مصاري (كسور الـfloat) لأربع خانات - نفس دقة السيرفر. */
export function roundMoney(value: number): number {
  return Math.round(value * 10000) / 10000;
}
