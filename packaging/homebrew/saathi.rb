# Homebrew cask template, filled at release: the Release workflow sets `version`
# and `sha256` (the SHA-256 of Saathi-macOS.dmg as listed in SHA256SUMS) and
# attaches the filled saathi.rb to the release. The zero placeholder below
# never matches a real download, so an unfilled cask fails closed.
cask "saathi" do
  version "0.0.0"
  sha256 "0000000000000000000000000000000000000000000000000000000000000000"

  url "https://github.com/shivasharma12342012-commits/Saathi/releases/download/v#{version}/Saathi-macOS.dmg",
      verified: "github.com/shivasharma12342012-commits/Saathi/"
  name "Saathi"
  desc "Open-source voice and screen agent that clicks and types in your apps"
  homepage "https://saathi.run/"

  livecheck do
    url :url
    strategy :github_latest
  end

  depends_on arch: :arm64
  depends_on macos: ">= :sonoma"

  app "Saathi.app"

  zap trash: [
    "~/.config/saathi",
    "~/.saathi",
    "~/Library/Application Support/Saathi",
    "~/Library/Logs/Saathi",
    "~/Library/Preferences/ai.saathi.app.plist",
  ]

  caveats <<~EOS
    Saathi is not notarized yet. The first time you open it, macOS blocks it:
    open System Settings > Privacy & Security and click Open Anyway.
  EOS
end
