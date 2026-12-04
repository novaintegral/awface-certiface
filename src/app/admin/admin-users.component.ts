import { Component, OnInit } from '@angular/core';
import { Router } from '@angular/router';
import { AwfaceService } from '../awface/awface.service';
import { AwfaceAdminRole, AwfaceAdminUser, AwfaceTenant } from '../awface/models';
import { AWFACE_VERSION } from '../core/release-version';

/** 1.3.0 - Usuários do AWFace: papel (ADMIN, SUPERVISOR, ANALYST) e Tenants atribuídos para a Mesa de Verificação. */
@Component({
  selector: 'app-admin-users',
  templateUrl: './admin-users.component.html',
  styleUrls: ['./admin.component.scss'],
})
export class AdminUsersComponent implements OnInit {
  readonly awfaceVersion = AWFACE_VERSION;
  readonly roles: { value: AwfaceAdminRole; label: string; help: string }[] = [
    { value: 'ADMIN', label: 'Administrador', help: 'Cadastra Tenants e usuários e vê a Mesa de todos os Tenants.' },
    { value: 'SUPERVISOR', label: 'Supervisor', help: 'Analisa jornadas e vê os indicadores dos analistas dos Tenants atribuídos.' },
    { value: 'ANALYST', label: 'Analista', help: 'Analisa as jornadas dos Tenants atribuídos.' },
  ];

  users: AwfaceAdminUser[] = [];
  tenants: AwfaceTenant[] = [];
  selected: AwfaceAdminUser = this.blankUser();
  message = '';
  error = '';

  constructor(private awfaceService: AwfaceService, private router: Router) {}

  ngOnInit(): void {
    this.load();
    this.awfaceService.listTenants().subscribe({ next: tenants => this.tenants = tenants });
  }

  load(): void {
    this.awfaceService.listAdminUsers().subscribe({
      next: users => this.users = users,
      error: error => this.error = this.describeError(error, 'Não foi possível carregar os usuários.'),
    });
  }

  newUser(): void {
    this.message = '';
    this.error = '';
    this.selected = this.blankUser();
  }

  select(user: AwfaceAdminUser): void {
    this.message = '';
    this.error = '';
    this.selected = { ...user, password: '', tenantIds: [...(user.tenantIds || [])] };
  }

  hasTenant(tenantId: string): boolean {
    return this.selected.tenantIds.includes(tenantId);
  }

  toggleTenant(tenantId: string, checked: boolean): void {
    this.selected.tenantIds = checked
      ? [...this.selected.tenantIds, tenantId]
      : this.selected.tenantIds.filter(id => id !== tenantId);
  }

  roleLabel(role: AwfaceAdminRole): string {
    return this.roles.find(item => item.value === role)?.label || role;
  }

  roleHelp(role: AwfaceAdminRole): string {
    return this.roles.find(item => item.value === role)?.help || '';
  }

  save(): void {
    this.message = '';
    this.error = '';
    this.awfaceService.saveAdminUser(this.selected).subscribe({
      next: user => {
        this.message = 'Usuário salvo.';
        this.select(user);
        this.load();
      },
      error: error => this.error = this.describeError(error, 'Não foi possível salvar o usuário.'),
    });
  }

  logout(): void {
    this.awfaceService.logoutAdmin();
    this.router.navigateByUrl('/admin');
  }

  private blankUser(): AwfaceAdminUser {
    return { email: '', displayName: '', role: 'ANALYST', active: true, password: '', tenantIds: [] };
  }

  private describeError(error: any, fallback: string): string {
    const body = error?.error;
    if (Array.isArray(body) && body.length) {
      return body.map((item: { message?: string }) => item.message).filter(Boolean).join(' ');
    }

    return body?.detail || body?.message || fallback;
  }
}
