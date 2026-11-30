# 또또파일변환기 (DdoddoConvert)

파일 확장자를 안전하게 바꾸는 윈도우 프로그램입니다.
이름 뒤의 확장자만 고치면 파일이 열리지 않습니다. 또또파일변환기는 내용을 새 형식으로 다시 만들어서, 바꾼 파일이 그대로 열리게 합니다.

## 사용법

1. 파일을 창에 끌어다 놓거나 **파일 추가**를 누릅니다.
2. 이미지, 음원, 영상, 문서 중 어떤 종류인지 자동으로 정해집니다. 다른 종류의 파일을 넣으면 그 종류로 바로 바뀝니다. 위쪽 종류 칸을 누르면 그 종류의 파일을 고르는 창이 열립니다.
3. **바꿀 확장자**에서 원하는 형식을 고릅니다. 넣은 파일로 만들 수 있는 형식만 나옵니다.
4. **바꾸기**를 누릅니다. 새 파일은 원본 옆(또는 고른 폴더)에 만들어지고, 원본은 그대로 남습니다.

## 바꿀 수 있는 형식

| 종류 | 넣을 수 있는 파일 | 바꿀 수 있는 형식 |
|---|---|---|
| 이미지 | PNG, JPG, WEBP, BMP, GIF, TIFF, ICO, HEIC, AVIF | PNG, JPG, WEBP, BMP, GIF, TIFF, ICO, AVIF |
| 음원 | MP3, WAV, M4A, AAC, FLAC, WMA, OGG, OPUS | MP3, WAV, M4A, FLAC, WMA |
| 영상 | MP4, MOV, M4V, AVI, MKV, WMV, WEBM | MP4, WMV |
| 문서 (Word) | DOCX, DOC, RTF, ODT, TXT, PDF | DOCX, PDF, DOC, RTF, ODT, TXT, HTML, XPS |
| 문서 (Excel) | XLSX, XLSM, XLS, CSV, ODS | XLSX, XLS, CSV, ODS, PDF |
| 문서 (PowerPoint) | PPTX, PPT, ODP | PPTX, PPT, ODP, PDF |

### 이미지와 문서 사이

| 바꾸기 | 넣을 수 있는 파일 | 바꿀 수 있는 형식 |
|---|---|---|
| 문서 → 이미지 | PDF, Word, Excel, PowerPoint 문서 | JPG, PNG (한 쪽마다 한 장, 여러 쪽이면 `이름-1.jpg`, `이름-2.jpg`) |
| 이미지 → 문서 | 모든 이미지 | PDF, DOCX (그림 한 장이 한 쪽에 들어감) |

- PDF를 그림으로 바꿀 때는 윈도우에 들어 있는 PDF 기능을 쓰므로 Office가 없어도 됩니다.

- 음원과 영상은 윈도우에 들어 있는 변환 기능을 씁니다. 읽을 수 있는 입력 형식은 PC에 설치된 코덱에 따라 다를 수 있습니다.
- `ffmpeg.exe`를 프로그램 폴더 안 `ffmpeg` 폴더에 두거나 PATH에 두면 음원은 OGG, OPUS, 영상은 MKV, MOV, AVI, WEBM까지 바꿀 수 있습니다.
- 문서는 PC에 설치된 Microsoft Office(Word, Excel, PowerPoint)로 바꿉니다. Office가 없으면 문서는 바꿀 수 없습니다.

## 안전장치

- **원본을 바꾸지 않습니다.** 항상 새 파일을 만들고, 같은 이름이 있으면 `이름 (2).jpg`처럼 번호를 붙입니다.
- **실제 형식을 확인합니다.** 이름은 `.jpg`인데 내용이 PNG인 파일처럼 확장자가 잘못 붙은 파일을 알려 주고, 실제 형식 기준으로 바꿉니다. 내용은 그대로 두고 확장자만 바로잡을 수도 있습니다.
- **결과를 다시 열어 봅니다.** 바꾼 파일이 제대로 열리지 않으면 실패로 알리고, 반쯤 만들어진 파일은 지웁니다.
- 암호가 걸린 문서는 바꾸지 않고 알려 줍니다. 문서 속 매크로는 실행하지 않습니다.
- Office가 응답하지 않으면 3분 뒤(큰 파일은 더 길게) 멈추고 알려 줍니다. 이때 이 프로그램이 띄운 Office만 닫고, 사용자가 열어 둔 Office 창은 건드리지 않습니다.

## 알아 둘 점

- 움직이는 GIF를 PNG나 JPG로 바꾸면 첫 장면만 남습니다. WEBP나 GIF로는 움직임이 유지됩니다.
- 투명한 부분이 있는 그림을 JPG나 BMP로 바꾸면 투명한 부분이 흰색이 됩니다.
- Excel 파일을 CSV로 바꾸면 첫 번째 시트의 값만 저장됩니다.
- PDF를 Word 문서로 바꾸면 모양이 원본과 조금 달라질 수 있습니다.

## 설치

[Releases](../../releases)에서 `DdoddoConvert-버전-win-x64.zip`을 받아 압축을 풀고 `DdoddoConvert.exe`를 실행합니다. 따로 설치할 것은 없습니다.

- 윈도우 10(2004 이상) 또는 윈도우 11, 64비트

## 직접 빌드

.NET 10 SDK가 필요합니다.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1            # 빌드
powershell -ExecutionPolicy Bypass -File build.ps1 -Test      # 변환 시험까지 (Office 필요)
powershell -ExecutionPolicy Bypass -File build.ps1 -Package   # 배포용 zip
```

## 라이선스

MIT License. 함께 들어 있는 Magick.NET, ImageMagick과 그 라이브러리의 고지는 `THIRD-PARTY-NOTICES.txt`에 있습니다.
