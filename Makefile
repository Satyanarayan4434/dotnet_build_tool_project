CONFIG ?= Release
SLN = CafeStock.sln
API_PROJ = src/CafeStock.Api/CafeStock.Api.csproj
WEB_PROJ = src/CafeStock.Web/CafeStock.Web.csproj

.PHONY: all restore build test publish clean docker-up docker-down

all: restore build test publish

restore:
	dotnet restore $(SLN)

build:
	dotnet build $(SLN) -c $(CONFIG) --no-restore

test:
	dotnet test $(SLN) -c $(CONFIG) --no-build --verbosity normal

publish:
	rm -rf artifacts
	dotnet publish $(API_PROJ) -c $(CONFIG) -o artifacts/api --no-build
	dotnet publish $(WEB_PROJ) -c $(CONFIG) -o artifacts/web --no-build

clean:
	dotnet clean $(SLN) -c $(CONFIG)
	rm -rf artifacts

docker-up:
	docker compose up --build -d

docker-down:
	docker compose down
