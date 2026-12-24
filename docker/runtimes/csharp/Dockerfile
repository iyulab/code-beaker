# C# 런타임 Docker 이미지
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS dotnet10

FROM node:24-slim AS node

FROM mcr.microsoft.com/dotnet/sdk:11.0

# SDK 는 하나(11.0)이고, 아직 지원되는 LTS 인 10.0 은 런타임과 참조 팩만 나란히 둔다 —
# net10.0 프로젝트가 자기 런타임에서 돌고, 인터넷이 막힌 세션에서도 빌드가 참조 팩을
# NuGet 에서 받으려 하지 않는다.
COPY --from=dotnet10 /usr/share/dotnet/shared /usr/share/dotnet/shared
COPY --from=dotnet10 /usr/share/dotnet/packs /usr/share/dotnet/packs

# 웹 화면이 딸린 .NET 프로젝트는 빌드하면서 npm 을 부른다. 세대는 nodejs 이미지와 같다.
# pnpm · yarn 은 corepack 이 프로젝트가 정한 판을 처음 쓸 때 받는다.
COPY --from=node /usr/local/bin/node /usr/local/bin/node
COPY --from=node /usr/local/lib/node_modules /usr/local/lib/node_modules
RUN ln -s ../lib/node_modules/npm/bin/npm-cli.js /usr/local/bin/npm \
    && ln -s ../lib/node_modules/npm/bin/npx-cli.js /usr/local/bin/npx \
    && ln -s ../lib/node_modules/corepack/dist/corepack.js /usr/local/bin/corepack \
    && corepack enable && node --version && npm --version

# 사용자 코드가 더 낮은 세대를 타깃하면(net8.0 등) 호스트가 요청한 런타임을 못 찾고
# 실패하므로, 상위 메이저로 넘어가도록 열어 둔다. 8.0 런타임을 나란히 깔지 않는 이유는
# 그것이 2026-11 에 지원을 마쳐 무패치 런타임을 계속 배포하게 되기 때문이다.
ENV DOTNET_ROLL_FORWARD=Major

# 보안: 비root 사용자 생성.
# .NET SDK 이미지는 Ubuntu 기반이라 UID 1000 을 stock `ubuntu` 계정이 이미 쓰고 있다.
# 이 리포의 런타임 이미지 네 개는 모두 UID 1000 으로 돌므로, 그 자리를 비우고 coderunner 에게 준다.
RUN if id -u ubuntu >/dev/null 2>&1; then userdel -r ubuntu; fi \
    && useradd -m -u 1000 -s /bin/bash coderunner

# 작업 디렉토리 설정 및 권한 부여
WORKDIR /workspace
RUN chown coderunner:coderunner /workspace

# 사용자 전환
USER coderunner

# 기본 명령어
CMD ["dotnet", "run", "--project", "/workspace"]
