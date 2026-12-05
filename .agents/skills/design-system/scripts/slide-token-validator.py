#!/usr/bin/env python3
(
    (
        '\nSlide Token Validator (Legacy Wrapper)\nNow delegates to html-token-validator.py for unified'
        ' HTML validation.\n\nFor new usage, prefer:\n  python html-token-validator.py --type slides\n  p'
        'ython html-token-validator.py --type infographics\n  python html-token-validator.py          '
        '             # All HTML assets\n'
    )
)

import sys
import subprocess
from pathlib import Path

SCRIPT_DIR = Path(__file__).parent
UNIFIED_VALIDATOR = SCRIPT_DIR / 'html-token-validator.py'


def main():
    """Delegate to unified html-token-validator.py with --type slides."""
    args = sys.argv[1:]

    # If no files specified, default to slides type
    if not args or all(arg.startswith('-') for arg in args):
        cmd = [sys.executable, str(UNIFIED_VALIDATOR), '--type', 'slides'] + args
    else:
        cmd = [sys.executable, str(UNIFIED_VALIDATOR)] + args

    result = subprocess.run(cmd)
    sys.exit(result.returncode)


if __name__ == '__main__':
    main()
