#!/usr/bin/env python3
"""Importa una sesión de captura como semillas del servidor.

Empareja cada línea de _urls.txt (path, en orden de petición) con su respuesta
res_plain correspondiente, y escribe seed/<path con / -> __>.json.

Uso: python tools/import_seeds.py [carpeta_captura]
"""
import glob
import os
import sys

CAP = sys.argv[1] if len(sys.argv) > 1 else r"C:\Users\jhon\priconner\priconne_capture"
SEED = os.path.join(os.path.dirname(__file__), "..", "src", "PriconneServer", "seed")
SEED = os.path.abspath(SEED)


def main():
    urls_path = os.path.join(CAP, "_urls.txt")
    if not os.path.exists(urls_path):
        print(f"No existe {urls_path}", file=sys.stderr)
        sys.exit(1)

    # paths en orden de petición
    paths = []
    for line in open(urls_path, encoding="utf-8"):
        line = line.strip()
        if not line:
            continue
        # formato: "HH:MM:SS  path\turl"
        after = line.split("  ", 1)[1] if "  " in line else line
        path = after.split("\t", 1)[0].strip()
        paths.append(path)

    res_files = sorted(glob.glob(os.path.join(CAP, "*_res_plain.bin")))
    os.makedirs(SEED, exist_ok=True)

    # Por cada path, quedarse con la respuesta MÁS GRANDE (la versión completa,
    # no un refresh parcial). Evita sobrescribir con respuestas truncadas.
    best = {}  # path -> (size, bytes)
    skipped = 0
    n = min(len(paths), len(res_files))
    for i in range(n):
        path = paths[i]
        if not path or path == "none" or "/" not in path:
            skipped += 1
            continue
        data = open(res_files[i], "rb").read()
        if data[:1] != b"{":
            skipped += 1
            continue
        if path not in best or len(data) > best[path][0]:
            best[path] = (len(data), data)

    for path, (size, data) in sorted(best.items()):
        out = os.path.join(SEED, path.replace("/", "__") + ".json")
        with open(out, "wb") as f:
            f.write(data)
        print(f"  {path}  ({size}B)")

    print(f"\nSemillas escritas: {len(best)}, saltadas: {skipped} "
          f"(paths={len(paths)}, responses={len(res_files)})")


if __name__ == "__main__":
    main()
