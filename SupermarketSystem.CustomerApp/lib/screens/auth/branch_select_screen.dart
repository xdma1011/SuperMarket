import 'package:flutter/material.dart';
import 'package:provider/provider.dart';
import '../../providers/branch_provider.dart';
import '../../providers/cart_provider.dart';
import '../../services/branch_service.dart';
import '../../theme/app_theme.dart';
import '../../widgets/app_widgets.dart';
import '../home_shell.dart';

class BranchSelectScreen extends StatefulWidget {
  const BranchSelectScreen({super.key});

  @override
  State<BranchSelectScreen> createState() => _BranchSelectScreenState();
}

class _BranchSelectScreenState extends State<BranchSelectScreen> {
  late Future<List<Branch>> _branchesFuture = BranchService.instance.getBranches();

  void _retry() => setState(() {
        _branchesFuture = BranchService.instance.getBranches();
      });

  Future<void> _select(Branch branch) async {
    final branches = context.read<BranchProvider>();
    final cart = context.read<CartProvider>();
    final changing = branches.branchId != null && branches.branchId != branch.id;

    // أسعار وأصناف كل فرع لحاله - سلة فرع ما بتنفع لفرع تاني.
    if (changing && !cart.isEmpty) {
      final ok = await showDialog<bool>(
        context: context,
        builder: (dialog) => AlertDialog(
          title: const Text('تغيير الفرع'),
          content: const Text('الأسعار والأصناف بتختلف من فرع لفرع، فالسلة الحالية رح تفضى.'),
          actions: [
            TextButton(onPressed: () => Navigator.of(dialog).pop(false), child: const Text('رجوع')),
            FilledButton(onPressed: () => Navigator.of(dialog).pop(true), child: const Text('غيّر الفرع')),
          ],
        ),
      );
      if (ok != true) return;
    }
    if (changing) cart.clear();

    await branches.select(branch.id, branch.name);
    if (!mounted) return;
    Navigator.of(context).pushAndRemoveUntil(MaterialPageRoute(builder: (_) => const HomeShell()), (route) => false);
  }

  @override
  Widget build(BuildContext context) {
    final currentId = context.watch<BranchProvider>().branchId;
    return Scaffold(
      appBar: AppBar(title: const Text('اختار فرعك')),
      body: ContentWidth(
        child: FutureBuilder<List<Branch>>(
          future: _branchesFuture,
          builder: (context, snapshot) {
            if (snapshot.connectionState != ConnectionState.done) {
              return const Center(child: CircularProgressIndicator());
            }
            if (snapshot.hasError) {
              return StateMessage.error(message: errorText(snapshot.error, 'ما قدرنا نجيب الفروع.'), onRetry: _retry);
            }
            final branches = snapshot.data ?? [];
            if (branches.isEmpty) {
              return const StateMessage(icon: Icons.store_outlined, title: 'ما في فروع متاحة حاليًا', message: 'جرّب بعد شوي أو تواصل مع المحل.');
            }
            return ListView.separated(
              padding: const EdgeInsets.fromLTRB(16, 8, 16, 24),
              itemCount: branches.length,
              separatorBuilder: (_, __) => const SizedBox(height: 10),
              itemBuilder: (context, index) {
                final branch = branches[index];
                final selected = branch.id == currentId;
                return Card(
                  clipBehavior: Clip.antiAlias,
                  child: ListTile(
                    contentPadding: const EdgeInsets.symmetric(horizontal: 16, vertical: 8),
                    leading: const CircleAvatar(backgroundColor: AppColors.accentSoft, child: Icon(Icons.storefront, color: AppColors.accent)),
                    title: Text(branch.name, style: const TextStyle(fontWeight: FontWeight.w700)),
                    trailing: Icon(selected ? Icons.check_circle : Icons.arrow_forward_ios,
                        size: selected ? 24 : 16, color: selected ? AppColors.green : AppColors.ink2),
                    onTap: () => _select(branch),
                  ),
                );
              },
            );
          },
        ),
      ),
    );
  }
}
