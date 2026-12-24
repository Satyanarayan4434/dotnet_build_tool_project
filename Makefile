CONFIG ?= Release
TEST_PROJ = tests/CafeStock.Tests/CafeStock.Tests.csproj

.PHONY: all restore build test publish clean docker-up docker-down

all: restore build test publish

restore:
	dotnet restore

build:
	dotnet build -c $(CONFIG) --no-restore

test:
	dotnet test $(TEST_PROJ) -c $(CONFIG) --verbosity normal

publish:
	rm -rf artifacts
	dotnet publish -c $(CONFIG) -o artifacts/app --no-build

clean:
	dotnet clean -c $(CONFIG)
	rm -rf artifacts

docker-up:
	docker compose up --build -d --wait

docker-down:
	docker compose down
