# Linux image for the list sync service, run as a scheduled job (RunOnce=true: one pass, then exit)
FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src
COPY *.csproj ./
RUN dotnet restore
COPY . ./
RUN dotnet publish -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/runtime:9.0
WORKDIR /app
COPY --from=build /app ./
ENV TZ=Asia/Dubai \
    RunOnce=true
ENTRYPOINT ["dotnet", "OFACSdnService.dll"]
