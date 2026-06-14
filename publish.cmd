@echo off
dotnet publish Power.csproj -r linux-x64 -p:PublishSingleFile=true --self-contained true -c Release -o publish