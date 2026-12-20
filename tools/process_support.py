"""Load the process supervisor from the matching Core checkout used by Data tooling."""
import importlib.util
import os
from pathlib import Path

tools = Path(os.environ.get("RISEON_CORE_TOOLS", Path(__file__).resolve().parents[2]/"Core/tools"))
source = tools/"process_progress.py"
if not source.is_file():
    raise RuntimeError("Data maintenance tools require Core 8 tools. Clone Core beside Data or set RISEON_CORE_TOOLS to its tools directory.")
spec = importlib.util.spec_from_file_location("riseon_process_progress", source)
supervisor = importlib.util.module_from_spec(spec)
spec.loader.exec_module(supervisor)
run_process = supervisor.run_process
