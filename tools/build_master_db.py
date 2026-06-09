#!/usr/bin/env python3
"""Reconstruye una SQLite limpia (master.db) desde los CSV legibles del dump 10052900.

Nombres de tabla = nombre de archivo CSV. Columnas = header del CSV.
Tipos inferidos por columna: INTEGER / REAL / TEXT.
"""
import csv
import os
import sqlite3
import sys

CSV_DIR = os.path.join("resources", "JP", "10052900", "csv")
OUT_DB = "master.db"


def infer_type(values):
    seen = False
    is_int = True
    is_real = True
    for v in values:
        if v is None or v == "":
            continue
        seen = True
        try:
            int(v)
        except ValueError:
            is_int = False
        try:
            float(v)
        except ValueError:
            is_real = False
        if not is_real:
            break
    if not seen:
        return "TEXT"
    if is_int:
        return "INTEGER"
    if is_real:
        return "REAL"
    return "TEXT"


def quote(name):
    return '"' + name.replace('"', '""') + '"'


def main():
    if not os.path.isdir(CSV_DIR):
        print(f"No existe {CSV_DIR}", file=sys.stderr)
        sys.exit(1)

    files = sorted(
        f for f in os.listdir(CSV_DIR)
        if f.endswith(".csv") and not f.startswith("v1_") and f != "sqlite_stat1.csv"
    )
    print(f"{len(files)} tablas a importar")

    if os.path.exists(OUT_DB):
        os.remove(OUT_DB)
    con = sqlite3.connect(OUT_DB)
    con.execute("PRAGMA journal_mode=OFF")
    con.execute("PRAGMA synchronous=OFF")

    for i, fn in enumerate(files, 1):
        table = fn[:-4]
        path = os.path.join(CSV_DIR, fn)
        with open(path, "r", encoding="utf-8", newline="") as fh:
            reader = csv.reader(fh)
            try:
                header = next(reader)
            except StopIteration:
                continue
            rows = list(reader)

        if not header:
            continue
        # inferir tipos por columna
        cols_t = []
        for ci, col in enumerate(header):
            vals = (r[ci] if ci < len(r) else "" for r in rows)
            cols_t.append((col, infer_type(vals)))

        col_defs = ", ".join(f"{quote(c)} {t}" for c, t in cols_t)
        con.execute(f"CREATE TABLE {quote(table)} ({col_defs})")
        placeholders = ", ".join("?" * len(header))
        ins = f"INSERT INTO {quote(table)} VALUES ({placeholders})"

        def norm(r):
            r = r[:len(header)] + [""] * (len(header) - len(r))
            return [None if v == "" else v for v in r]

        con.executemany(ins, (norm(r) for r in rows))
        if i % 100 == 0 or i == len(files):
            print(f"  [{i}/{len(files)}] {table} ({len(rows)} filas)")

    con.commit()
    con.execute("VACUUM")
    con.close()
    size = os.path.getsize(OUT_DB) / 1024 / 1024
    print(f"Listo: {OUT_DB} ({size:.1f} MB)")


if __name__ == "__main__":
    main()
