# Built from the repository root: docker build -f src/CodeBeaker.API/Dockerfile .
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /repo
COPY Directory.Build.props Directory.Packages.props NuGet.Config global.json README.md ./
COPY src/ src/
RUN dotnet publish src/CodeBeaker.API -c Release -o /app -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
EXPOSE 8080
ENTRYPOINT ["dotnet", "CodeBeaker.API.dll"]
