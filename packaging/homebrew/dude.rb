# Homebrew cask. scripts/release-manifests.py fills the version and checksums.
cask "dude" do
  arch arm: "arm64", intel: "x64"

  version "@VERSION@"
  sha256 arm:   "@SHA256_osx-arm64-dmg@",
         intel: "@SHA256_osx-x64-dmg@"

  url "https://github.com/diegostammer/dude/releases/download/v#{version}/dude-#{version}-osx-#{arch}.dmg"
  name "DUDE"
  desc "Database manager and SQL IDE for many engines"
  homepage "https://github.com/diegostammer/dude"

  depends_on macos: ">= :monterey"

  app "DUDE.app"

  zap trash: [
    "~/Library/Application Support/DUDE",
    "~/Library/Caches/DUDE",
    "~/Library/Logs/DUDE",
  ]
end
