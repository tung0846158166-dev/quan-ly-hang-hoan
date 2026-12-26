import { describe, expect, it } from "vitest";
import { aliasKey, itemKey, Matcher, modelKey } from "../src/match";
import vectors from "../../golden/match-vectors.json";

describe("nhận mã phụ giống hệt máy tính", () => {
  const matcher = new Matcher(vectors.catalog);
  it.each(vectors.cases.map((c, i) => [i, c] as const))("ca %i", (_i, c) => {
    expect({ sub: matcher.item(c.item), key: itemKey(c.item), alias: aliasKey(vectors.orderId, c.item) })
      .toEqual({ sub: c.sub, key: c.key, alias: c.alias });
  });
  it("gắn mã theo mẫu: một lần chọn, mọi màu / size khớp đúng một mã tự nhận, còn lại để trống", () => {
    const aliases = new Map(Object.entries(vectors.modelAliases));
    expect(vectors.models.map((m) => ({ sub: matcher.byModel(m.item, aliases), key: modelKey(m.item) })))
      .toEqual(vectors.models.map((m) => ({ sub: m.sub, key: m.key })));
  });
  it("mã đã chọn lan sang size khác cùng màu", () => {
    const aliases = new Map(Object.entries(vectors.aliases));
    expect(vectors.siblings.map((s) => matcher.sibling(s.item, aliases))).toEqual(vectors.siblings.map((s) => s.sub));
  });
});
