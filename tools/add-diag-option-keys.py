# -*- coding: utf-8 -*-
"""给 12 份本地化 CSV 追加「诊断模式」设置项的两条词条。

  dsp_option_diag_mode          —— mod 设置里的复选框标签
  dsp_option_diag_mode_tooltip  —— 复选框旁边的 info 悬浮说明

约定（见 SKILL §4 / §51 与 build.ps1 的门禁）：
  · 文件是 UTF-8 **带 BOM**、**LF** 换行，写完必须原样保留；
  · 一行一个 key,value；值里出现 ASCII 逗号就必须整格用 "..." 包起来；
  · 插在 `dsp_option_ui_scale_percent_tooltip` 之后（同属「设置项」语义，便于人工核对）；
  · 幂等：已经有这个 key 就跳过（可重复运行）。

用法： python tools\add-diag-option-keys.py [--dry]
"""
import io
import os
import sys

CSV_DIR = os.path.join(
    os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "mod", "Localization"
)
KEY_LABEL = "dsp_option_diag_mode"
KEY_TOOLTIP = "dsp_option_diag_mode_tooltip"
ANCHOR = "dsp_option_ui_scale_percent_tooltip"   # 插在这一行之后

# 语言 -> (label, tooltip)
TEXTS = {
    "zh.csv": (
        "诊断模式",
        "勾上后日志会输出本模组的详细诊断信息（排查问题用）；默认关闭，只保留关键警告与错误。",
    ),
    "zh-Hant.csv": (
        "診斷模式",
        "勾上後日誌會輸出本模組的詳細診斷資訊（排查問題用）；預設關閉，只保留關鍵警告與錯誤。",
    ),
    "en.csv": (
        "Diagnostic mode",
        "When enabled, the log prints this mod's detailed diagnostic messages (useful for "
        "troubleshooting). Off by default; only key warnings and errors are kept.",
    ),
    "ja.csv": (
        "診断モード",
        "オンにすると、このMODの詳細な診断情報がログに出力されます（トラブルシューティング用）。"
        "既定ではオフで、重要な警告とエラーのみが記録されます。",
    ),
    "ko.csv": (
        "진단 모드",
        "켜면 이 모드의 상세 진단 정보가 로그에 출력됩니다(문제 해결용). "
        "기본값은 꺼짐이며, 중요한 경고와 오류만 기록됩니다.",
    ),
    "ru.csv": (
        "Режим диагностики",
        "Если включено, в журнал выводятся подробные диагностические сообщения этого мода "
        "(для поиска неисправностей). По умолчанию выключено: остаются только важные "
        "предупреждения и ошибки.",
    ),
    "de.csv": (
        "Diagnosemodus",
        "Wenn aktiviert, schreibt das Log ausführliche Diagnosemeldungen dieser Mod "
        "(zur Fehlersuche). Standardmäßig aus; nur wichtige Warnungen und Fehler bleiben erhalten.",
    ),
    "fr.csv": (
        "Mode diagnostic",
        "Une fois activé, le journal affiche les messages de diagnostic détaillés de ce mod "
        "(pour le dépannage). Désactivé par défaut ; seuls les avertissements et erreurs "
        "importants sont conservés.",
    ),
    "es.csv": (
        "Modo de diagnóstico",
        "Si se activa, el registro muestra los mensajes de diagnóstico detallados de este mod "
        "(para solucionar problemas). Desactivado de forma predeterminada; solo se conservan "
        "los avisos y errores importantes.",
    ),
    "it.csv": (
        "Modalità diagnostica",
        "Se attiva, il registro mostra i messaggi diagnostici dettagliati di questa mod "
        "(per la risoluzione dei problemi). Disattivata per impostazione predefinita; "
        "restano solo avvisi ed errori importanti.",
    ),
    "pl.csv": (
        "Tryb diagnostyczny",
        "Po włączeniu dziennik zawiera szczegółowe komunikaty diagnostyczne tego moda "
        "(przydatne przy rozwiązywaniu problemów). Domyślnie wyłączony; pozostają tylko "
        "ważne ostrzeżenia i błędy.",
    ),
    "ptBR.csv": (
        "Modo de diagnóstico",
        "Quando ativado, o log exibe as mensagens de diagnóstico detalhadas deste mod "
        "(para solução de problemas). Desativado por padrão; apenas avisos e erros "
        "importantes são mantidos.",
    ),
}


def cell(value):
    """值里有 ASCII 逗号/引号就整格加引号（CSV 约定，见 SKILL §4 / §51）。"""
    if any(c in value for c in ',"'):
        return '"' + value.replace('"', '""') + '"'
    return value


def main():
    dry = "--dry" in sys.argv
    csvs = sorted(f for f in os.listdir(CSV_DIR) if f.endswith(".csv"))
    assert set(csvs) == set(TEXTS), "语种集合对不上：%s" % (set(csvs) ^ set(TEXTS))

    for name in csvs:
        path = os.path.join(CSV_DIR, name)
        raw = io.open(path, "rb").read()
        has_bom = raw.startswith(b"\xef\xbb\xbf")
        text = raw.decode("utf-8-sig")

        if (KEY_LABEL + ",") in text or (KEY_TOOLTIP + ",") in text:
            print("%-12s 已有词条，跳过" % name)
            continue

        crlf = "\r\n" in text
        nl = "\r\n" if crlf else "\n"
        lines = text.split(nl)

        idx = None
        for i, line in enumerate(lines):
            if line.split(",", 1)[0] == ANCHOR:
                idx = i
                break
        if idx is None:
            print("%-12s !! 找不到锚点 %s，未改动" % (name, ANCHOR))
            continue

        label, tooltip = TEXTS[name]
        new_rows = [
            "%s,%s" % (KEY_LABEL, cell(label)),
            "%s,%s" % (KEY_TOOLTIP, cell(tooltip)),
        ]
        lines[idx + 1:idx + 1] = new_rows
        out = nl.join(lines)

        if not dry:
            io.open(path, "wb").write(
                (b"\xef\xbb\xbf" if has_bom else b"") + out.encode("utf-8")
            )
        print("%-12s +2 键（插在 %s 之后，BOM=%s，%s）"
              % (name, ANCHOR, has_bom, "CRLF" if crlf else "LF"))

    # 复核：12 份键集合必须仍然一致，且两条 key 都在
    # （口径与 _tools\audit-release-parity.py 一致：跳过空行与 # 注释行）
    keysets = {}
    for name in csvs:
        t = io.open(os.path.join(CSV_DIR, name), encoding="utf-8-sig").read()
        keys = set()
        for line in t.splitlines():
            line = line.strip()
            if not line or line.startswith("#"):
                continue
            keys.add(line.split(",", 1)[0])
        keysets[name] = keys
    base_name, base = next(iter(keysets.items()))
    bad = [n for n, k in keysets.items() if k != base]
    print("\n键数：%s = %d" % (base_name, len(base)))
    print("两条新键都在：%s" % all(
        KEY_LABEL in k and KEY_TOOLTIP in k for k in keysets.values()))
    print("键集合不一致的语种：%s" % (bad if bad else "无 ✅"))
    if bad:
        for n in bad:
            print("  %s 缺 %s" % (n, sorted(base - keysets[n])[:6]))
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
