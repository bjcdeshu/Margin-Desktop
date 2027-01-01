import { describe, expect, it } from 'vitest';
import { inferAutoTargetLang, langLabel, targetLangLabel } from '../src/shared/format';

describe('language labels', () => {
  it('distinguishes source detection from the bilingual target', () => {
    expect(langLabel('auto')).toBe('自动检测');
    for (const value of ['auto', '', undefined, null]) expect(targetLangLabel(value)).toBe('自动 (中⇄英)');
    expect(targetLangLabel('en')).toBe('英文');
    expect(targetLangLabel('zh-cn')).toBe('简体中文');
    expect(targetLangLabel('other')).toBe('other');
  });
});

describe('inferAutoTargetLang', () => {
  it('counts non-whitespace Unicode scalars at the inclusive 15% boundary', () => {
    const text = '汉 字 词' + 'a'.repeat(16) + '😀';
    expect(inferAutoTargetLang(text)).toBe('en');
    expect(inferAutoTargetLang(text + 'a')).toBe('zh-CN');
    expect(inferAutoTargetLang('㐀豈')).toBe('en');
  });

  it.each(['', '  ', 'English', '中文かな', '日本語カナ', '中文한글'])('uses Chinese for "%s"', (text) => {
    expect(inferAutoTargetLang(text)).toBe('zh-CN');
  });
});
