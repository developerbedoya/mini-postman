#!/bin/bash
dotnet publish -r linux-arm64 -p:PublishSingleFile=true --self-contained false
