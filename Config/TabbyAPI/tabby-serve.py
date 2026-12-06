# Startet TabbyAPI (exllamav3) für llama-swap – aufgerufen über das Makro ${tabby} in config.yaml, z. B.
#   Tools/TabbyAPI/venv/Scripts/python.exe Config/TabbyAPI/tabby-serve.py --host 127.0.0.1 --port ${PORT} --disable-auth true
#       --model-name <Ordner in Data/Models/exl3> --max-seq-len 32768 --cache-size 32768 --cache-mode 8,8
# TabbyAPI erwartet seinen eigenen Ordner als Arbeitsordner (Vorlagen, config.yml); die Modelle liegen aber in
# Data/Models/exl3. Darum: Arbeitsordner wechseln, Modellordner als absoluten Pfad mitgeben, dann main.py starten.
# Alle übrigen Schalter gehen unverändert an TabbyAPI (python main.py --help zeigt sie).
import os
import runpy
import sys

root = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))
tabby = os.path.join(root, "Tools", "TabbyAPI")
models = os.path.join(root, "Data", "Models", "exl3")

args = sys.argv[1:]
if "--model-dir" in args:
    i = args.index("--model-dir")
    if i + 1 < len(args) and not os.path.isabs(args[i + 1]):
        args[i + 1] = os.path.join(root, args[i + 1])
else:
    args = ["--model-dir", models] + args

# Ausgaben landen im Protokoll von llama-swap: immer UTF-8, nie an einem Zeichen scheitern
for stream in (sys.stdout, sys.stderr):
    try:
        stream.reconfigure(encoding="utf-8", errors="replace")
    except Exception:
        pass

os.chdir(tabby)
sys.path.insert(0, tabby)
sys.argv = [os.path.join(tabby, "main.py")] + args
runpy.run_path(os.path.join(tabby, "main.py"), run_name="__main__")
