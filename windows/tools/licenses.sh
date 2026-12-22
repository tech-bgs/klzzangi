#!/bin/zsh
# Writes the license texts of the programs bundled in the ready-made app: licenses.sh <output file>
N=~/.nuget/packages
mit='Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.'
part() { print -r -- "
==================== $1 ====================
"; }
file() { [[ -f $1 ]] || { echo "missing license: $1" >&2; exit 1; }; cat "$1"; }
{
  print -r -- "클짱이 윈도우 앱 안에 들어 있는 다른 프로그램들의 사용 조건이에요.
License texts of the third-party programs bundled in the Klzzangi Windows app."
  part "Whisper.net 1.9.6"; file $N/whisper.net/1.9.6/LICENSE
  part "whisper.cpp / ggml (MIT) - Copyright (c) 2023-2026 The ggml authors"; print -r -- "$mit"
  part "NAudio 3.4.0 (MIT) - © Mark Heath 2026"; print -r -- "$mit"
  part "Microsoft WebView2 SDK"; file $N/microsoft.web.webview2/1.0.4402.50/LICENSE.txt; file $N/microsoft.web.webview2/1.0.4402.50/NOTICE.txt
  part ".NET runtime and System.* libraries (MIT)"; file $N/microsoft.netcore.app.runtime.win-x64/10.0.16/LICENSE.TXT; file $N/microsoft.netcore.app.runtime.win-x64/10.0.16/THIRD-PARTY-NOTICES.TXT
  part ".NET Windows Desktop runtime"; file $N/microsoft.windowsdesktop.app.runtime.win-x64/10.0.16/LICENSE
} > "$1"
