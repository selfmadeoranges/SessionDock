# SessionDock

Mirabox StreamDock 293S에 Claude Code와 Codex 세션을 띄우고, 세션 상태를 키 색으로 보여주는 Stream Dock 플러그인이다.

- 설계: [docs/design.md](docs/design.md)
- 용어: [GLOSSARY.md](GLOSSARY.md)
- 결정 기록: [docs/adr](docs/adr)

## 빌드와 테스트

```powershell
dotnet build SessionDock.sln
dotnet test SessionDock.sln
```

## 설치

플러그인을 빌드해서 Stream Dock 플러그인 폴더에 설치한다. 실행 중인 플러그인 파일이 잠겨 있어서 Stream Dock을 껐다가 다시 켠다.

```powershell
powershell -ExecutionPolicy Bypass -File scripts\install-plugin.ps1
```

설치한 뒤 Stream Dock의 동작 목록에서 SessionDock 분류의 "세션 키"를 키에 끌어다 놓는다.

## 기기 없이 키 모습 보기

예시 세션 네 개를 키 이미지(PNG)로 그려서 폴더에 저장한다.

```powershell
src\SessionDock.Plugin\bin\Debug\net8.0-windows\SessionDock.Plugin.exe --render-samples <폴더>
```

## 로그

플러그인은 창 없이 돌기 때문에 `%LOCALAPPDATA%\SessionDock\plugin.log`에 로그를 남긴다. 플러그인이 시작될 때마다 새로 쓴다.
