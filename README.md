# Ancient Boon Reroll

A mod for Slay the Spire 2. [Get it on the Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3816214795).

Don't like the three boons an Ancient offered you? Reroll them.

Every Ancient, at the start of the run and at the start of each act, gets a **Reroll** option that deals you a new set of boons. The run is still random, but one bad offer no longer decides it before it has started. The game already does the same thing with the Driftwood relic.

Rerolls are per player, so in co-op everyone rerolls their own offer without waiting on anyone else.

## Undo a boon

Some boons only show you what they gave after you take them, like a random card. Now when you take a boon, the Ancient stops on a page with two buttons. **Keep** finishes the event as normal. **Undo** puts everything back the way it was and shows you the offer again, including any rerolls you'd made.

Taking the same boon again gives the same result, so Undo is for trying a boon and switching to another one. It won't re-roll what a boon gives you.

Golden Compass and Fur Coat change the map, so they can't be undone. When you take one of those, you only get a Keep button and a note explaining why.

**Co-op:** this mod changes gameplay, so everyone in the lobby needs the same version of it or the game won't let them join.

## Known limitations

- If you save and quit while you're at an Ancient, you get its original offer back when you reload, without your rerolls.
- The mod's own text is in English or Simplified Chinese, following the game's language setting (Traditional Chinese too).

## Building

You need the .NET 9 SDK. Run `dotnet build -c Release`. It uses your installed copy of the game if it finds one, and public reference assemblies if it doesn't. The mod is `bin/Release/net9.0/Sts2AncientReroll.dll` plus `Sts2AncientReroll.json`.

Built for game version 0.111.1. Some code comments mention `docs/`, `research/` and `tools/` files from my own workspace. They aren't in this repo and you don't need them to build.

## License

The code in this repo is under the [MIT license](LICENSE). This is an unofficial fan mod. Slay the Spire 2 belongs to Mega Crit, and none of the game's files are included.

## 简体中文

不满意先古之民给出的三个选项？可以重掷。每位先古之民（开局时和每一幕开始时）都会多出一个“重掷”选项，给你一组新的选项。多人游戏中，每位玩家各自重掷自己的选项。

**撤销：**选择一个选项后，会停在一个有两个按钮的页面。“保留”照常结束事件；“撤销”会把一切恢复原样，并重新显示选项（包括你重掷过的）。再次选择同一个选项会得到相同的结果。黄金罗盘和皮草大衣会改变地图，因此无法撤销。

多人游戏中，所有玩家都需要安装相同版本的本模组，否则无法加入。

本模组的界面文字支持简体中文和繁體中文，跟随游戏的语言设置。
