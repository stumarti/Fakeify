# Build from the repository root:
#   docker build -f src/Fakeify.Server/Dockerfile -t fakeify-server .
#   docker run -p 5577:5577 fakeify-server
FROM python:3.12-slim AS pdfium
WORKDIR /src
COPY tools/fetch_pdfium.py tools/
RUN python tools/fetch_pdfium.py linux-x64

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY src/Fakeify.Core/ src/Fakeify.Core/
COPY src/Fakeify.Documents/ src/Fakeify.Documents/
COPY --from=pdfium /src/src/Fakeify.Documents/native/ src/Fakeify.Documents/native/
COPY src/Fakeify.Proxy/ src/Fakeify.Proxy/
COPY src/Fakeify.Server/ src/Fakeify.Server/
RUN dotnet publish src/Fakeify.Server/Fakeify.Server.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app .
ENV FAKEIFY_URLS=http://0.0.0.0:5577
EXPOSE 5577
USER app
ENTRYPOINT ["dotnet", "fakeify-server.dll"]
