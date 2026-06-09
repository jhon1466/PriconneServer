#!/usr/bin/env python3
"""Des-ofusca master_jp.db (nombres de tabla/columna en hash) usando el dump legible
10052900 como referencia, comparando el CONTENIDO (los valores no están ofuscados).

Produce master_full.db con nombres legibles y los datos de la versión NUEVA.
"""
import csv
import os
import sqlite3
import sys

READABLE_CSV = os.path.join("resources", "JP", "10052900", "csv")
HASH_DB = "master_jp.db"
OUT_DB = "master_full.db"
SAMPLE = 80  # filas a muestrear para firmas


def col_set(values):
    return frozenset(str(v) for v in values if v is not None and str(v) != "")


def load_readable():
    """nombre_tabla -> (headers, set valores col0, set valores por columna)"""
    out = {}
    for fn in os.listdir(READABLE_CSV):
        if not fn.endswith(".csv") or fn.startswith("v1_") or fn == "sqlite_stat1.csv":
            continue
        path = os.path.join(READABLE_CSV, fn)
        with open(path, encoding="utf-8", newline="") as fh:
            r = csv.reader(fh)
            try:
                header = next(r)
            except StopIteration:
                continue
            rows = [row for _, row in zip(range(SAMPLE), r)]
        if not header or not rows:
            continue
        colsets = []
        for ci in range(len(header)):
            colsets.append(col_set(row[ci] for row in rows if ci < len(row)))
        out[fn[:-4]] = (header, colsets[0], colsets)
    return out


def load_hashed(con):
    """tabla_hash -> (cols_hash, [set valores por columna] muestreados)"""
    tables = [t[0] for t in con.execute(
        "select name from sqlite_master where type='table' and name like 'v1_%'")]
    out = {}
    for t in tables:
        cols = [d[1] for d in con.execute(f'PRAGMA table_info("{t}")')]
        if not cols:
            continue
        try:
            rows = con.execute(f'SELECT * FROM "{t}" LIMIT {SAMPLE}').fetchall()
        except sqlite3.Error:
            continue
        colsets = []
        for ci in range(len(cols)):
            colsets.append(col_set(row[ci] for row in rows))
        out[t] = (cols, colsets)
    return out


def align_columns(rcolsets, hcolsets):
    """Alinea columnas legibles (R) a columnas hash (H) preservando el orden,
    maximizando la similitud (jaccard) total. Devuelve {ri: hi}."""
    m, n = len(rcolsets), len(hcolsets)
    NEG = -1.0
    # dp[i][j] = mejor puntuación alineando R[i:] con H[j:]
    dp = [[0.0] * (n + 1) for _ in range(m + 1)]
    for i in range(m - 1, -1, -1):
        for j in range(n - 1, -1, -1):
            sim = jaccard(rcolsets[i], hcolsets[j])
            match = (sim if sim > 0 else NEG) + dp[i + 1][j + 1]
            skip_h = dp[i][j + 1]          # saltar columna hash (insertada)
            dp[i][j] = max(match, skip_h)
    # reconstruir
    mapping = {}
    i = j = 0
    while i < m and j < n:
        sim = jaccard(rcolsets[i], hcolsets[j])
        match = (sim if sim > 0 else NEG) + dp[i + 1][j + 1]
        if match >= dp[i][j + 1]:
            if sim > 0:
                mapping[i] = j
            i += 1
            j += 1
        else:
            j += 1
    return mapping


def jaccard(a, b):
    if not a or not b:
        return 0.0
    inter = len(a & b)
    if inter == 0:
        return 0.0
    return inter / len(a | b)


def main():
    print("Cargando dump legible...")
    readable = load_readable()
    print(f"  {len(readable)} tablas legibles")
    print("Cargando master_jp.db (hash)...")
    con = sqlite3.connect(HASH_DB)
    hashed = load_hashed(con)
    print(f"  {len(hashed)} tablas hash")

    # ---- 1) emparejar tablas: la col0 legible (PK/id) debe aparecer como alguna columna hash ----
    table_map = {}   # readable_table -> hash_table
    used = set()
    for rname, (header, pk, colsets) in readable.items():
        best_t, best_score = None, 0.0
        for htable, (hcols, hsets) in hashed.items():
            if htable in used:
                continue
            score = max((jaccard(pk, hs) for hs in hsets), default=0.0)
            if score > best_score:
                best_score, best_t = score, htable
        if best_t and best_score >= 0.5:
            table_map[rname] = best_t
            used.add(best_t)

    print(f"\nTablas emparejadas: {len(table_map)}/{len(readable)}")

    # ---- 2) emparejar columnas dentro de cada tabla, y reconstruir legible ----
    if os.path.exists(OUT_DB):
        os.remove(OUT_DB)
    out = sqlite3.connect(OUT_DB)

    only_key = set(sys.argv[1:]) or None
    built = 0
    for rname, htable in table_map.items():
        if only_key and rname not in only_key:
            continue
        header, _, rcolsets = readable[rname]
        hcols, hcolsets = hashed[htable]

        # mapear cada columna legible a la columna hash con mayor solape de valores.
        col_to_hash = {}
        used_h = set()
        for ci in range(len(header)):
            best_h, best_s = None, 0.15  # umbral mínimo para evitar mapeos basura
            for hi, hs in enumerate(hcolsets):
                if hi in used_h:
                    continue
                s = jaccard(rcolsets[ci], hs)
                if s > best_s:
                    best_s, best_h = s, hi
            if best_h is not None:
                col_to_hash[ci] = best_h
                used_h.add(best_h)

        # crear tabla legible con columnas mapeadas y volcar datos nuevos
        qcols = ", ".join('"' + c.replace('"', '""') + '"' for c in header)
        out.execute(f'CREATE TABLE "{rname}" ({qcols})')
        placeholders = ", ".join("?" * len(header))
        rows = con.execute(f'SELECT * FROM "{htable}"').fetchall()
        data = []
        for row in rows:
            data.append(tuple(row[col_to_hash[ci]] if ci in col_to_hash else None
                              for ci in range(len(header))))
        out.executemany(f'INSERT INTO "{rname}" VALUES ({placeholders})', data)
        built += 1
        print(f"  [{built}] {rname}: {len(rows)} filas (mapeadas {len(col_to_hash)}/{len(header)} cols)")

    out.commit()
    out.close()
    print(f"\nListo: {OUT_DB} con {built} tablas.")


if __name__ == "__main__":
    main()
