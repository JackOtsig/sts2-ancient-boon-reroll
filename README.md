# Time Machine - Undo & Reroll

A mod for Slay the Spire 2. [Get it on the Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3816214795).

Take back a choice and make a different one. This mod used to be Ancient Boon Reroll. It still does that, and now it also covers ? rooms, card rewards, shops, rest sites and fights.

## Ancients

Every Ancient gets a **Reroll** option that deals you a new set of boons. After you take a boon you can **Keep** it, or **Undo** it and go back to the offer, including any rerolls you'd made.

## ? rooms

When an event ends, there's an **Undo** next to Proceed. It puts everything back and starts the event again, so you can choose something else.

## Card rewards

After you take a card, the rewards list gets an **Undo** row until you move on. It puts the card back and offers you the same cards again. Gold, potions and relics you took from the list stay with you.

## Shops

An **Undo** button names your last purchase and takes it back: you get your gold, and the item goes back on sale at the same price. Press it again for the purchase before that. It works for cards, relics, potions and card removal. If you also use Potion Toss, a potion you sell to the shopkeeper can be undone the same way.

## Rest sites

After you rest, smith or do anything else, **Undo** is there next to Proceed. With Miniature Tent it takes back one choice at a time.

## Fights

The pause menu gets a **Restart Fight** button that puts the fight back to the start of turn 1, with the same opening hand and the same enemies. In ? rooms it's **Restart Event**. In co-op only the host has the button, and it restarts the room for everyone without anyone leaving the run.

## Good to know

- There's no limit on any of it unless you set one (see Settings below).
- Making the same choice again gives the same result. Undo is for choosing something else.
- In co-op, everyone undoes their own choices. Events the group votes on are the exception: Undo is put to a vote too.
- In shops and at rest sites, you can't undo something once anything else has changed, like drinking the potion you bought.
- You can't undo a ? room or a boon once you've traded with another player (Co-op Reward Trading).
- Golden Compass and Fur Coat change the map, so they can't be undone.
- Three events have no Undo: Battleworn Dummy, Crystal Sphere and War Historian, Repy. Choosing a fight in an event can't be undone either. Restart works for all of these.
- If an event started the fight, Restart goes back to the start of the event.
- Restart can't bring back a run you've already lost, and everyone has to be connected to use it.

## Settings

With SSMM (Slay the Spire Mod Menu) 0.2.0 or newer you can choose how much of this you get:

- Turn each part on or off: rerolls, boon undo, ? rooms, card rewards, shops and rest sites.
- Limit rerolls at each Ancient, and undos in each room. Both count per player, and 0 means no limit.
- Hide Restart, limit restarts in each room, and choose whether it asks before restarting.

In co-op everyone uses the host's settings, from the next run. Without SSMM you get everything with no limits.

**Co-op:** this mod changes gameplay, so everyone in the lobby needs the same version of it or the game won't let them join.

## Known limitations

- If you save and quit while you're at an Ancient, you get its original offer back when you reload, without your rerolls.
- The mod's own text is in English or Simplified Chinese, following the game's language setting (Traditional Chinese too).

![](docs/image.png)

![](docs/01-reroll.png)

![](docs/02-boon-undo.png)

![](docs/03-reward-undo.png)

![](docs/04-shop-undo.png)

![](docs/05-event-undo.png)

![](docs/06-rest-undo.png)

![](docs/07-restart.png)

![](docs/08-settings.png)

## Building

You need the .NET 9 SDK. Run `dotnet build -c Release`. It uses your installed copy of the game if it finds one, and public reference assemblies if it doesn't. The mod is `bin/Release/net9.0/Sts2AncientReroll.dll` plus `Sts2AncientReroll.json`.

Built for game version 0.111.1. Some code comments mention `docs/`, `research/` and `tools/` files from my own workspace. They aren't in this repo and you don't need them to build.

## License

The code in this repo is under the [MIT license](LICENSE). This is an unofficial fan mod. Slay the Spire 2 belongs to Mega Crit, and none of the game's files are included.

## 简体中文

撤回一次选择，换一个试试。本模组原名 Ancient Boon Reroll，现在也支持问号房间、卡牌奖励、商店、休息处和战斗。

**先古之民：**可以重掷选项；选择赐福后，可以保留或撤销。黄金罗盘和皮草大衣会改变地图，因此无法撤销。

**问号房间：**事件结束时，“前进”旁边会多出“撤销”，把一切恢复原样并重新开始该事件。

**卡牌奖励：**拿走一张牌后，奖励列表中会出现“撤销”，离开前都可以把牌放回去重新选择。

**商店：**“撤销”按钮会显示你最近一次购买的物品，点击即可退回：金币返还，物品以原价重新上架。可以逐个撤销，卡牌、遗物、药水和移除卡牌都支持。如果同时使用 Potion Toss，卖给商人的药水也可以这样撤销。买来的药水喝掉之后就不能撤销了。

**休息处：**做出选择后，可以撤销并重新选择。

**战斗：**暂停菜单中新增“重新开始战斗”，回到第一回合开始时，起始手牌和敌人都相同。多人游戏中只有房主有此按钮，对所有玩家生效，不会断开连接。

默认均无次数限制。再次做出同样的选择会得到相同的结果。做出选择后，如果又与其他玩家交易过，问号房间和先古之民处的选择就不能再撤销。

**设置：**使用 SSMM（Slay the Spire Mod Menu）0.2.0 或更新版本时，可以分别开关重掷、撤销赐福、问号房间、卡牌奖励、商店和休息处的撤销，限制每位先古之民的重掷次数和每个房间的撤销次数（按玩家计算，0 表示不限次数），隐藏“重新开始”、限制每个房间的重新开始次数，并选择重新开始前是否确认。多人游戏中从下一局起使用房主的设置。不使用 SSMM 时全部开启且不限次数。

多人游戏中，所有玩家都需要安装相同版本的本模组，否则无法加入。

本模组的界面文字支持简体中文和繁體中文，跟随游戏的语言设置。
